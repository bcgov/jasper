import type { AnyPDFViewerStrategy } from '@/components/documents/strategies/PDFStrategyFactory';
import type { AnnotationChange } from '@/composables/useAnnotationPersistence';
import type NutrientViewer from '@nutrient-sdk/viewer';
import type { Annotation, Instance, List } from '@nutrient-sdk/viewer';
import { ref } from 'vue';

type NutrientViewerApi = typeof NutrientViewer;

interface UseDocumentAnnotationStateOptions {
  getInstance: () => Instance | undefined;
  getStrategy: () => AnyPDFViewerStrategy;
  nutrientViewer: NutrientViewerApi;
  hasContentEditorSave: () => boolean;
}

interface AnnotationEventHandlers {
  onAnnotationsChanged?: (change: AnnotationChange) => void;
  onContentEditorSave: () => void;
}

type DocumentChangeOperation = {
  type?: string;
};

export interface DisposableAnnotationOperation {
  dispose(): void | Promise<void>;
}

export function useDocumentAnnotationState({
  getInstance,
  getStrategy,
  nutrientViewer,
  hasContentEditorSave,
}: UseDocumentAnnotationStateOptions) {
  const canApprove = ref(false);
  const pendingOperations = new Set<DisposableAnnotationOperation>();
  let registeredInstance: Instance | undefined;
  let annotationsChangedHandler:
    ((change: AnnotationChange) => void) | undefined;
  let contentEditorSaveHandler: (() => void) | undefined;
  let disposePromise: Promise<void> | undefined;
  let disposed = false;

  const getLoadedInstance = (): Instance => {
    const instance = getInstance();

    if (!instance) {
      throw new Error(
        'Cannot inspect annotations before the viewer is loaded.'
      );
    }

    return instance;
  };

  async function hasImageAnnotation(
    instance: Instance,
    pageIndex: number,
    requiredDescriptions: string[] | undefined
  ): Promise<boolean> {
    const annotations = await instance.getAnnotations(pageIndex);

    return (
      annotations.filter((annotation) => {
        if (
          !(annotation instanceof nutrientViewer.Annotations.ImageAnnotation)
        ) {
          return false;
        }

        return (
          annotation.contentType?.includes('image') &&
          (!requiredDescriptions ||
            (annotation.description !== null &&
              requiredDescriptions.includes(annotation.description)))
        );
      }).size > 0
    );
  }

  async function checkDocumentForAnnotations(): Promise<boolean> {
    const instance = getLoadedInstance();
    const requiredDescriptions =
      getStrategy().getRequiredApprovalAnnotations?.();

    for (let pageIndex = 0; pageIndex < instance.totalPageCount; pageIndex++) {
      if (await hasImageAnnotation(instance, pageIndex, requiredDescriptions)) {
        return true;
      }
    }

    return false;
  }

  async function updateCanApprove(): Promise<void> {
    canApprove.value = await checkDocumentForAnnotations();
  }

  async function hasUserAnnotations(
    instance: Instance,
    pageIndex: number
  ): Promise<boolean> {
    const annotations = await instance.getAnnotations(pageIndex);

    return annotations.some(
      (annotation) =>
        !(annotation instanceof nutrientViewer.Annotations.WidgetAnnotation) &&
        !(annotation instanceof nutrientViewer.Annotations.LinkAnnotation)
    );
  }

  // Content editor saves are document-wide, so any save counts as touching the appended page.
  // Returns undefined when the document has no appended page.
  async function isAppendedPageEdited(): Promise<boolean | undefined> {
    const instance = getLoadedInstance();
    const appendedPageIndex = getStrategy().getAppendedPageIndex?.(
      instance.totalPageCount
    );

    if (appendedPageIndex === undefined || appendedPageIndex < 1) {
      return undefined;
    }

    return (
      hasContentEditorSave() ||
      (await hasUserAnnotations(instance, appendedPageIndex))
    );
  }

  function handleDocumentChange(operations?: DocumentChangeOperation[]): void {
    if (
      operations?.some((operation) => operation.type === 'contentEditorSave')
    ) {
      contentEditorSaveHandler?.();
    }
  }

  function handleAnnotationsChanged(
    type: AnnotationChange['type'],
    annotations: List<Annotation>
  ): void {
    console.log(type, annotations);

    annotationsChangedHandler?.({
      type,
      annotationIds: annotations.map((annotation) => annotation.id).toArray(),
    });
    void updateCanApprove().catch((error) => {
      console.error('Failed to inspect annotations after a change:', error);
    });
  }

  const handleAnnotationsCreated = (annotations: List<Annotation>) =>
    handleAnnotationsChanged('create', annotations);
  const handleAnnotationsUpdated = (annotations: List<Annotation>) =>
    handleAnnotationsChanged('update', annotations);
  const handleAnnotationsDeleted = (annotations: List<Annotation>) =>
    handleAnnotationsChanged('delete', annotations);

  function registerEventListeners({
    onAnnotationsChanged,
    onContentEditorSave,
  }: AnnotationEventHandlers): void {
    if (disposed) {
      throw new Error('Cannot register annotation listeners after disposal.');
    }

    const instance = getLoadedInstance();

    unregisterEventListeners();
    registeredInstance = instance;
    annotationsChangedHandler = onAnnotationsChanged;
    contentEditorSaveHandler = onContentEditorSave;

    instance.addEventListener('annotations.create', handleAnnotationsCreated);
    instance.addEventListener('annotations.update', handleAnnotationsUpdated);
    instance.addEventListener('annotations.delete', handleAnnotationsDeleted);
    instance.addEventListener('document.change', handleDocumentChange);
  }

  function unregisterEventListeners(): void {
    if (!registeredInstance) {
      return;
    }

    registeredInstance.removeEventListener(
      'annotations.create',
      handleAnnotationsCreated
    );
    registeredInstance.removeEventListener(
      'annotations.update',
      handleAnnotationsUpdated
    );
    registeredInstance.removeEventListener(
      'annotations.delete',
      handleAnnotationsDeleted
    );
    registeredInstance.removeEventListener(
      'document.change',
      handleDocumentChange
    );

    registeredInstance = undefined;
    annotationsChangedHandler = undefined;
    contentEditorSaveHandler = undefined;
  }

  function trackPendingOperation(
    operation: DisposableAnnotationOperation
  ): () => void {
    if (disposed) {
      throw new Error('Cannot track an annotation operation after disposal.');
    }

    pendingOperations.add(operation);
    return () => pendingOperations.delete(operation);
  }

  async function dispose(): Promise<void> {
    if (disposePromise) {
      return disposePromise;
    }

    disposed = true;
    unregisterEventListeners();
    const operations = [...pendingOperations];
    pendingOperations.clear();

    disposePromise = (async () => {
      const results = await Promise.allSettled(
        operations.map((operation) =>
          Promise.resolve().then(() => operation.dispose())
        )
      );
      const errors = results
        .filter(
          (result): result is PromiseRejectedResult =>
            result.status === 'rejected'
        )
        .map((result) => result.reason);

      if (errors.length > 0) {
        throw new AggregateError(
          errors,
          'Failed to dispose pending annotation operations.'
        );
      }
    })();

    return disposePromise;
  }

  return {
    canApprove,
    dispose,
    isAppendedPageEdited,
    registerEventListeners,
    trackPendingOperation,
    unregisterEventListeners,
    updateCanApprove,
  };
}
