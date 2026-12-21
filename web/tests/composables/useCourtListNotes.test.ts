import {
  getAppearanceKey,
  getNoteLabels,
} from '@/components/courtlist/courtListNoteContext';
import { useCourtListNotes } from '@/components/courtlist/useCourtListNotes';
import { ArtifactService } from '@/services/ArtifactService';
import { IHttpService } from '@/services/HttpService';
import { CourtListAppearance } from '@/types/courtlist';
import { ArtifactType, NoteArtifact } from '@/types/UserArtifact';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const appearance = (overrides: Partial<CourtListAppearance> = {}) =>
  ({
    appearanceId: 'appearance-1',
    physicalFileId: 'civil-1',
    justinNo: 'criminal-1',
    courtDivisionCd: 'I',
    courtClassCd: 'C',
    ...overrides,
  }) as CourtListAppearance;

const note = (overrides: Partial<NoteArtifact> = {}): NoteArtifact => ({
  id: 'note-1',
  artifactType: ArtifactType.NOTE,
  labels: {
    physicalFileId: 'civil-1',
    courtClassCd: 'C',
    division: 'I',
    appearanceId: 'appearance-1',
  },
  content: 'A note',
  tags: ['urgent'],
  ...overrides,
});

describe('court list notes', () => {
  let service: ArtifactService;

  beforeEach(() => {
    service = new ArtifactService({} as IHttpService);
  });

  it('uses the criminal file identifier and requires complete context', () => {
    expect(
      getNoteLabels(appearance({ courtDivisionCd: 'R', courtClassCd: 'A' }))
    ).toEqual({
      physicalFileId: 'criminal-1',
      courtClassCd: 'A',
      division: 'R',
      appearanceId: 'appearance-1',
    });
    expect(getNoteLabels(appearance({ physicalFileId: '' }))).toBeNull();
  });

  it('searches once per file and matches notes to the correct appearance', async () => {
    const first = appearance();
    const second = appearance({ appearanceId: 'appearance-2' });
    const search = vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      note(),
      note({
        id: 'note-2',
        labels: { ...note().labels, appearanceId: 'appearance-2' },
      }),
      note({
        id: 'other',
        labels: { ...note().labels, appearanceId: 'other' },
      }),
    ]);
    const state = useCourtListNotes(service);

    await state.load([first, second]);

    expect(search).toHaveBeenCalledOnce();
    expect(search).toHaveBeenCalledWith({
      artifactType: ArtifactType.NOTE,
      labelMatches: { physicalFileId: 'civil-1', courtClassCd: 'C' },
    });
    expect(state.notesByAppearanceId.value[getAppearanceKey(first)]).toEqual([
      note(),
    ]);
    expect(state.notesByAppearanceId.value[getAppearanceKey(second)]).toEqual([
      note({
        id: 'note-2',
        labels: { ...note().labels, appearanceId: 'appearance-2' },
      }),
    ]);
  });

  it('persists creation, edits and deletion without mutating state on failures', async () => {
    const selected = appearance();
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([]);
    const create = vi
      .spyOn(service, 'createArtifact')
      .mockResolvedValue(note());
    const update = vi
      .spyOn(service, 'updateArtifact')
      .mockResolvedValue(note({ content: 'Changed', tags: ['review'] }));
    const remove = vi
      .spyOn(service, 'deleteArtifact')
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce();
    const consoleError = vi
      .spyOn(console, 'error')
      .mockImplementation(() => {});
    const state = useCourtListNotes(service);
    await state.load([selected]);
    const key = getAppearanceKey(selected);

    expect(await state.create(selected, 'A note', ['urgent'])).toBe(true);
    expect(create).toHaveBeenCalledWith({
      artifactType: ArtifactType.NOTE,
      labels: note().labels,
      content: 'A note',
      tags: ['urgent'],
    });
    expect(
      await state.update(key, note({ content: 'Changed', tags: ['review'] }))
    ).toBe(true);
    expect(update).toHaveBeenCalledWith(
      'note-1',
      note({ content: 'Changed', tags: ['review'] })
    );
    expect(await state.remove(key, 'note-1')).toBe(false);
    expect(state.notesByAppearanceId.value[key]).toHaveLength(1);
    expect(state.error.value).toContain('could not be deleted');
    expect(await state.remove(key, 'note-1')).toBe(true);
    expect(state.notesByAppearanceId.value[key]).toEqual([]);
    expect(remove).toHaveBeenCalledTimes(2);
    consoleError.mockRestore();
  });

  it('surfaces partial search failures and permits a retry', async () => {
    const search = vi
      .spyOn(service, 'searchArtifacts')
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce([note()]);
    const consoleError = vi
      .spyOn(console, 'error')
      .mockImplementation(() => {});
    const state = useCourtListNotes(service);
    await state.load([appearance()]);
    expect(state.loadError.value).toContain('could not be loaded');
    await state.load([appearance()]);
    expect(state.loadError.value).toBe('');
    expect(
      state.notesByAppearanceId.value[getAppearanceKey(appearance())]
    ).toEqual([note()]);
    expect(search).toHaveBeenCalledTimes(2);
    consoleError.mockRestore();
  });

  it('does not replace a newer court list with an older response', async () => {
    let resolveOld!: (notes: NoteArtifact[]) => void;
    vi.spyOn(service, 'searchArtifacts')
      .mockReturnValueOnce(
        new Promise((resolve) => {
          resolveOld = resolve;
        })
      )
      .mockResolvedValueOnce([]);
    const state = useCourtListNotes(service);
    const old = state.load([appearance()]);
    const next = appearance({
      physicalFileId: 'civil-2',
      appearanceId: 'appearance-2',
    });
    await state.load([next]);
    resolveOld([note()]);
    await old;
    expect(state.notesByAppearanceId.value).toEqual({
      [getAppearanceKey(next)]: [],
    });
    expect(state.loading.value).toBe(false);
  });

  it('reloads the current list when a save completes after a new search', async () => {
    let resolveCreate!: (created: NoteArtifact) => void;
    vi.spyOn(service, 'searchArtifacts')
      .mockResolvedValueOnce([])
      .mockResolvedValueOnce([])
      .mockResolvedValueOnce([note()]);
    vi.spyOn(service, 'createArtifact').mockReturnValue(
      new Promise((resolve) => {
        resolveCreate = resolve;
      })
    );
    const state = useCourtListNotes(service);
    const selected = appearance();
    await state.load([selected]);
    const saving = state.create(selected, 'A note', ['urgent']);
    await state.load([selected]);
    resolveCreate(note());
    await saving;
    expect(state.notesByAppearanceId.value[getAppearanceKey(selected)]).toEqual(
      [note()]
    );
  });
});
