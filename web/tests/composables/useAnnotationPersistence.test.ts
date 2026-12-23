import type { AnnotationDocumentContext } from '@/components/documents/strategies/AnnotationDocumentContext';
import { useAnnotationPersistence } from '@/composables/useAnnotationPersistence';
import type { ArtifactService } from '@/services/ArtifactService';
import { AnnotationArtifact, ArtifactType } from '@/types/UserArtifact';
import type { InstantJSON, Instance } from '@nutrient-sdk/viewer';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const context: AnnotationDocumentContext = {
  documentKey: 'civil-document:file-1:doc-1',
  sourceDocumentId: 'doc-1',
  documentHash: 'sha256:current',
  documentSourceDate: '2026-12-01T00:00:00.000Z',
  labels: {
    physicalFileId: 'file-1',
    division: 'Civil',
    courtClassCd: 'A',
  },
};

const savedArtifact: AnnotationArtifact = {
  id: 'artifact-1',
  artifactType: ArtifactType.ANNOTATION,
  labels: context.labels,
  documentKey: context.documentKey,
  documentId: context.sourceDocumentId,
  documentHash: context.documentHash,
  documentSourceDate: context.documentSourceDate,
  annotationData: JSON.stringify({
    format: 'https://pspdfkit.com/instant-json/v1',
    pdfId: {
      permanent: 'saved-permanent-id',
      changing: 'saved-changing-id',
    },
    annotations: [{ id: 'annotation-1' }],
  }),
  isStale: false,
};

describe('useAnnotationPersistence', () => {
  const searchArtifacts = vi.fn();
  const upsertArtifact = vi.fn();
  const exportInstantJSON = vi.fn();
  const artifactService = {
    searchArtifacts,
    upsertArtifact,
  } as unknown as ArtifactService;
  const instance = {
    exportInstantJSON,
  } as unknown as Instance;

  const createSubject = ({
    debounceMs = 100,
    maxRetries = 2,
    retryDelayMs = 10,
  } = {}) =>
    useAnnotationPersistence({
      artifactService,
      getInstance: () => instance,
      debounceMs,
      maxRetries,
      retryDelayMs,
    });

  beforeEach(() => {
    vi.useFakeTimers();
    searchArtifacts.mockReset();
    searchArtifacts.mockResolvedValue([]);
    upsertArtifact.mockReset();
    upsertArtifact.mockResolvedValue(savedArtifact);
    exportInstantJSON.mockReset();
    exportInstantJSON.mockResolvedValue({
      format: 'https://pspdfkit.com/instant-json/v1',
      pdfId: {
        permanent: 'current-permanent-id',
        changing: 'current-changing-id',
      },
      annotations: [{ id: 'current-annotation' }],
    } satisfies InstantJSON);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('searches by document key and returns saved Instant JSON', async () => {
    searchArtifacts.mockResolvedValue([savedArtifact]);
    const subject = createSubject();

    await expect(subject.loadSavedAnnotations(context)).resolves.toEqual({
      format: 'https://pspdfkit.com/instant-json/v1',
      annotations: [{ id: 'annotation-1' }],
    });
    expect(searchArtifacts).toHaveBeenCalledWith({
      artifactType: ArtifactType.ANNOTATION,
      labelMatches: { physicalFileId: 'file-1' },
      documentKey: context.documentKey,
    });
  });

  it('rejects duplicate or invalid saved annotation artifacts', async () => {
    const duplicateSubject = createSubject();
    searchArtifacts.mockResolvedValue([savedArtifact, savedArtifact]);

    await expect(
      duplicateSubject.loadSavedAnnotations(context)
    ).rejects.toThrow('Multiple annotation artifacts were found');

    const invalidSubject = createSubject();
    searchArtifacts.mockResolvedValue([
      { ...savedArtifact, annotationData: 'not-json' },
    ]);

    await expect(invalidSubject.loadSavedAnnotations(context)).rejects.toThrow(
      'Saved annotations are invalid'
    );
  });

  it('debounces events and saves complete Instant JSON', async () => {
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);

    subject.scheduleSave();
    subject.scheduleSave();
    await vi.advanceTimersByTimeAsync(99);
    expect(upsertArtifact).not.toHaveBeenCalled();

    await vi.advanceTimersByTimeAsync(1);

    expect(exportInstantJSON).toHaveBeenCalledTimes(1);
    expect(upsertArtifact).toHaveBeenCalledWith({
      artifactType: ArtifactType.ANNOTATION,
      labels: context.labels,
      documentKey: context.documentKey,
      documentId: context.sourceDocumentId,
      documentHash: context.documentHash,
      documentSourceDate: context.documentSourceDate,
      annotationData: JSON.stringify({
        format: 'https://pspdfkit.com/instant-json/v1',
        annotations: [{ id: 'current-annotation' }],
      }),
      isStale: false,
    });
  });

  it('stamps the appearance id only on annotations touched in this session', async () => {
    exportInstantJSON.mockResolvedValue({
      format: 'https://pspdfkit.com/instant-json/v1',
      annotations: [
        { id: 'created' },
        { id: 'existing', customData: { appearanceId: 'old' } },
        { id: 'untouched' },
        { id: 'deleted' },
        { id: 'updated', customData: { other: 1 } },
      ],
    });
    const subject = createSubject();
    await subject.loadSavedAnnotations({ ...context, appearanceId: 'app-1' });

    subject.scheduleSave({ type: 'create', annotationIds: ['created'] });
    subject.scheduleSave({
      type: 'update',
      annotationIds: ['existing', 'updated'],
    });
    subject.scheduleSave({ type: 'create', annotationIds: ['deleted'] });
    subject.scheduleSave({ type: 'delete', annotationIds: ['deleted'] });
    await vi.advanceTimersByTimeAsync(100);

    const saved = JSON.parse(upsertArtifact.mock.calls[0][0].annotationData);
    expect(saved.annotations).toEqual([
      { id: 'created', customData: { appearanceId: 'app-1' } },
      { id: 'existing', customData: { appearanceId: 'app-1' } },
      { id: 'untouched' },
      { id: 'deleted' },
      { id: 'updated', customData: { other: 1, appearanceId: 'app-1' } },
    ]);
  });

  it('does not stamp annotations when the context has no appearance id', async () => {
    exportInstantJSON.mockResolvedValue({
      format: 'https://pspdfkit.com/instant-json/v1',
      annotations: [{ id: 'created' }],
    });
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);

    subject.scheduleSave({ type: 'create', annotationIds: ['created'] });
    await vi.advanceTimersByTimeAsync(100);

    const saved = JSON.parse(upsertArtifact.mock.calls[0][0].annotationData);
    expect(saved.annotations).toEqual([{ id: 'created' }]);
  });

  it('serializes saves and persists a change that occurs during a save', async () => {
    let finishFirstSave!: () => void;
    upsertArtifact
      .mockReturnValueOnce(
        new Promise((resolve) => {
          finishFirstSave = () => resolve(savedArtifact);
        })
      )
      .mockResolvedValue(savedArtifact);
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);

    subject.scheduleSave();
    await vi.advanceTimersByTimeAsync(100);
    subject.scheduleSave();
    expect(upsertArtifact).toHaveBeenCalledTimes(1);

    finishFirstSave();
    await vi.runAllTimersAsync();

    expect(exportInstantJSON).toHaveBeenCalledTimes(2);
    expect(upsertArtifact).toHaveBeenCalledTimes(2);
  });

  it('retries transient failures and reports saved after recovery', async () => {
    const failure = new Error('save failed');
    upsertArtifact
      .mockRejectedValueOnce(failure)
      .mockRejectedValueOnce(failure)
      .mockResolvedValue(savedArtifact);
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);

    subject.scheduleSave();
    await vi.advanceTimersByTimeAsync(100);

    expect(subject.saveStatus.value).toBe('saving');
    await vi.advanceTimersByTimeAsync(30);

    expect(upsertArtifact).toHaveBeenCalledTimes(3);
    expect(subject.saveStatus.value).toBe('saved');
    expect(subject.saveError.value).toBeUndefined();
  });

  it('stops retrying at the limit and allows a manual retry', async () => {
    const failure = new Error('save failed');
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    upsertArtifact.mockRejectedValue(failure);
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);

    subject.scheduleSave();
    await vi.advanceTimersByTimeAsync(130);

    expect(upsertArtifact).toHaveBeenCalledTimes(3);
    expect(subject.saveStatus.value).toBe('error');
    expect(subject.saveError.value).toBe(failure);
    expect(errorSpy).toHaveBeenCalledWith(
      `Failed to autosave annotations for document key ${context.documentKey}:`,
      failure
    );

    upsertArtifact.mockResolvedValue(savedArtifact);
    await subject.retry();

    expect(upsertArtifact).toHaveBeenCalledTimes(4);
    expect(subject.saveStatus.value).toBe('saved');
    expect(subject.saveError.value).toBeUndefined();
  });

  it('flushes a pending debounced save during disposal', async () => {
    const subject = createSubject();
    await subject.loadSavedAnnotations(context);
    subject.scheduleSave();

    await subject.dispose();

    expect(upsertArtifact).toHaveBeenCalledTimes(1);
    await vi.runAllTimersAsync();
    expect(upsertArtifact).toHaveBeenCalledTimes(1);
  });
});
