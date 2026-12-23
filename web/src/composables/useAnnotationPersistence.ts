import type { AnnotationDocumentContext } from '@/components/documents/strategies/AnnotationDocumentContext';
import type { ArtifactService } from '@/services/ArtifactService';
import { AnnotationArtifact, ArtifactType } from '@/types/UserArtifact';
import type { Instance, InstantJSON } from '@nutrient-sdk/viewer';
import { ref, shallowRef } from 'vue';

interface UseAnnotationPersistenceOptions {
  artifactService: ArtifactService;
  getInstance: () => Instance | undefined;
  debounceMs?: number;
  maxRetries?: number;
  retryDelayMs?: number;
}

export type AnnotationSaveStatus = 'idle' | 'saving' | 'saved' | 'error';

export interface AnnotationChange {
  type: 'create' | 'update' | 'delete';
  annotationIds: string[];
}

function removePdfId(instantJSON: InstantJSON): InstantJSON {
  const portableInstantJSON = { ...instantJSON };
  delete portableInstantJSON.pdfId;
  return portableInstantJSON;
}

function wait(delayMs: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, delayMs));
}

export function useAnnotationPersistence({
  artifactService,
  getInstance,
  debounceMs = 1000, // 1sec wait before saving annotations
  maxRetries = 2,
  retryDelayMs = 1000,
}: UseAnnotationPersistenceOptions) {
  if (maxRetries < 0 || !Number.isInteger(maxRetries)) {
    throw new Error('maxRetries must be a non-negative integer.');
  }

  let context: AnnotationDocumentContext | undefined;
  let saveTimer: ReturnType<typeof setTimeout> | undefined;
  let savePromise: Promise<void> | undefined;
  let disposePromise: Promise<void> | undefined;
  let dirty = false;
  let disposed = false;
  // Annotations created or modified in this viewer session. The live viewer annotations never get
  // the appearanceId, so every export has to stamp these again.
  const touchedAnnotationIds = new Set<string>();
  const saveStatus = ref<AnnotationSaveStatus>('idle');
  const saveError = shallowRef<unknown>();

  async function loadSavedAnnotations(
    documentContext: AnnotationDocumentContext
  ): Promise<InstantJSON | undefined> {
    if (disposed) {
      throw new Error('Cannot load annotations after persistence disposal.');
    }

    const physicalFileId = documentContext.labels.physicalFileId;
    if (!physicalFileId) {
      throw new Error(
        'Cannot load annotations without a physical file identifier.'
      );
    }

    context = documentContext;
    touchedAnnotationIds.clear();
    const artifacts = await artifactService.searchArtifacts({
      artifactType: ArtifactType.ANNOTATION,
      labelMatches: { physicalFileId },
      documentKey: documentContext.documentKey,
    });
    const annotations = artifacts.filter(
      (artifact): artifact is AnnotationArtifact =>
        artifact.artifactType === ArtifactType.ANNOTATION
    );

    if (annotations.length > 1) {
      throw new Error(
        `Multiple annotation artifacts were found for document key ${documentContext.documentKey}.`
      );
    }
    if (annotations.length === 0) {
      return undefined;
    }

    try {
      // Remove pdfId so that the annotations are portable and not tied to a specific PDF instance.
      return removePdfId(
        JSON.parse(annotations[0].annotationData) as InstantJSON
      );
    } catch (error) {
      throw new Error(
        `Saved annotations are invalid for document key ${documentContext.documentKey}.`,
        { cause: error }
      );
    }
  }

  function trackAnnotationChange(change?: AnnotationChange): void {
    change?.annotationIds.forEach((id) => {
      if (change.type === 'delete') {
        touchedAnnotationIds.delete(id);
      } else {
        touchedAnnotationIds.add(id);
      }
    });
  }

  function stampAppearanceId(
    instantJSON: InstantJSON,
    appearanceId: string | undefined
  ): InstantJSON {
    if (!appearanceId || touchedAnnotationIds.size === 0) {
      return instantJSON;
    }

    return {
      ...instantJSON,
      annotations: instantJSON.annotations?.map((annotation) =>
        touchedAnnotationIds.has(annotation.id)
          ? {
              ...annotation,
              customData: { ...annotation.customData, appearanceId },
            }
          : annotation
      ),
    };
  }

  // Hold off on saving annotations until the debounce timer triggers.
  // This should prevent frequent saves by waiting for a short period of inactivity before actually persisting annotations.
  function scheduleSave(change?: AnnotationChange): void {
    if (disposed || !context) {
      return;
    }

    trackAnnotationChange(change);

    dirty = true;
    if (saveTimer) {
      clearTimeout(saveTimer);
    }
    saveTimer = setTimeout(() => {
      saveTimer = undefined;
      void flush().catch(() => undefined);
    }, debounceMs);
  }

  async function persistAnnotations(
    activeContext: AnnotationDocumentContext,
    instance: Instance
  ): Promise<void> {
    let attempt = 0;

    while (true) {
      try {
        const instantJSON = stampAppearanceId(
          removePdfId(await instance.exportInstantJSON()),
          activeContext?.labels['appearanceId'] ?? undefined
        );
        console.log('Persisting annotations with instantJSON:', instantJSON);
        console.log(`Saving ${instantJSON?.annotations?.length} annotations`);
        await artifactService.upsertArtifact<AnnotationArtifact>({
          artifactType: ArtifactType.ANNOTATION,
          labels: activeContext.labels,
          documentKey: activeContext.documentKey,
          documentId: activeContext.sourceDocumentId,
          documentHash: activeContext.documentHash,
          documentSourceDate: activeContext.documentSourceDate,
          annotationData: JSON.stringify(instantJSON),
          isStale: false,
        });
        return;
      } catch (error) {
        if (attempt >= maxRetries) {
          throw error;
        }

        await wait(retryDelayMs * 2 ** attempt);
        attempt += 1;
      }
    }
  }

  async function savePendingChanges(): Promise<void> {
    saveStatus.value = 'saving';
    saveError.value = undefined;

    try {
      while (dirty) {
        dirty = false;
        const activeContext = context;
        const instance = getInstance();

        if (!activeContext || !instance) {
          dirty = true;
          throw new Error(
            'Cannot save annotations before the viewer is loaded.'
          );
        }

        await persistAnnotations(activeContext, instance);
      }

      saveStatus.value = 'saved';
    } catch (error) {
      dirty = true;
      saveStatus.value = 'error';
      saveError.value = error;
      console.error(
        `Failed to autosave annotations for document key ${context?.documentKey ?? 'unknown'}:`,
        error
      );
      throw error;
    }
  }

  async function flush(): Promise<void> {
    if (saveTimer) {
      clearTimeout(saveTimer);
      saveTimer = undefined;
    }
    if (!dirty) {
      return savePromise;
    }
    if (savePromise) {
      return savePromise;
    }

    const currentSave = savePendingChanges();
    savePromise = currentSave;

    try {
      await currentSave;
    } finally {
      if (savePromise === currentSave) {
        savePromise = undefined;
      }
    }
  }

  async function dispose(): Promise<void> {
    if (disposePromise) {
      return disposePromise;
    }

    disposed = true;
    disposePromise = (async () => {
      await flush();
      context = undefined;
      touchedAnnotationIds.clear();
    })();

    return disposePromise;
  }

  async function retry(): Promise<void> {
    if (disposed) {
      throw new Error('Cannot retry annotation persistence after disposal.');
    }

    if (savePromise) {
      await savePromise.catch(() => undefined);
    }

    return flush();
  }

  return {
    dispose,
    flush,
    loadSavedAnnotations,
    retry,
    saveError,
    saveStatus,
    scheduleSave,
  };
}
