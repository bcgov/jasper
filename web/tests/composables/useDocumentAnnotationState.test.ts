import { useDocumentAnnotationState } from '@/composables/useDocumentAnnotationState';
import type { AnyPDFViewerStrategy } from '@/components/documents/strategies/PDFStrategyFactory';
import type NutrientViewer from '@nutrient-sdk/viewer';
import type { Instance } from '@nutrient-sdk/viewer';
import { beforeEach, describe, expect, it, vi } from 'vitest';

class ImageAnnotation {
  contentType?: string;
  description: string | null = null;

  constructor(values: Partial<ImageAnnotation> = {}) {
    Object.assign(this, values);
  }
}

class WidgetAnnotation {}
class LinkAnnotation {}
class TextAnnotation {}

const nutrientViewer = {
  Annotations: {
    ImageAnnotation,
    WidgetAnnotation,
    LinkAnnotation,
  },
} as unknown as typeof NutrientViewer;

const createAnnotations = (annotations: unknown[]) => ({
  filter: (predicate: (annotation: unknown) => boolean) => ({
    size: annotations.filter(predicate).length,
  }),
  some: (predicate: (annotation: unknown) => boolean) =>
    annotations.some(predicate),
});

const createIdList = (ids: string[]) => ({
  map: (selector: (annotation: { id: string }) => string) => ({
    toArray: () => ids.map((id) => selector({ id })),
  }),
});

describe('useDocumentAnnotationState', () => {
  let instance: Instance | undefined;
  let strategy: AnyPDFViewerStrategy;
  let hasContentEditorSave: boolean;
  const getAnnotations = vi.fn();
  const addEventListener = vi.fn();
  const removeEventListener = vi.fn();

  const createSubject = () =>
    useDocumentAnnotationState({
      getInstance: () => instance,
      getStrategy: () => strategy,
      nutrientViewer,
      hasContentEditorSave: () => hasContentEditorSave,
    });

  beforeEach(() => {
    getAnnotations.mockReset();
    addEventListener.mockReset();
    removeEventListener.mockReset();
    instance = {
      getAnnotations,
      addEventListener,
      removeEventListener,
      totalPageCount: 0,
    } as unknown as Instance;
    strategy = {} as AnyPDFViewerStrategy;
    hasContentEditorSave = false;
  });

  it('throws when annotations are inspected before the viewer is loaded', async () => {
    instance = undefined;
    const { updateCanApprove } = createSubject();

    await expect(updateCanApprove()).rejects.toThrow(
      'Cannot inspect annotations before the viewer is loaded.'
    );
  });

  it('allows approval when a required image annotation is present', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 2,
    } as unknown as Instance;
    strategy = {
      getRequiredApprovalAnnotations: () => ['Signature'],
    } as AnyPDFViewerStrategy;
    getAnnotations
      .mockResolvedValueOnce(
        createAnnotations([
          new ImageAnnotation({
            contentType: 'image/png',
            description: 'Initials',
          }),
        ])
      )
      .mockResolvedValueOnce(
        createAnnotations([
          new ImageAnnotation({
            contentType: 'image/png',
            description: 'Signature',
          }),
        ])
      );
    const { canApprove, updateCanApprove } = createSubject();

    await updateCanApprove();

    expect(canApprove.value).toBe(true);
    expect(getAnnotations).toHaveBeenNthCalledWith(1, 0);
    expect(getAnnotations).toHaveBeenNthCalledWith(2, 1);
  });

  it('rejects non-image and mismatched approval annotations', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 1,
    } as unknown as Instance;
    strategy = {
      getRequiredApprovalAnnotations: () => ['Signature'],
    } as AnyPDFViewerStrategy;
    getAnnotations.mockResolvedValue(
      createAnnotations([
        new TextAnnotation(),
        new ImageAnnotation({
          contentType: 'image/png',
          description: 'Initials',
        }),
        new ImageAnnotation({
          contentType: 'application/pdf',
          description: 'Signature',
        }),
      ])
    );
    const { canApprove, updateCanApprove } = createSubject();

    await updateCanApprove();

    expect(canApprove.value).toBe(false);
  });

  it('allows approval for any image annotation when no descriptions are required', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 1,
    } as unknown as Instance;
    getAnnotations.mockResolvedValue(
      createAnnotations([
        new ImageAnnotation({
          contentType: 'image/jpeg',
          description: null,
        }),
      ])
    );
    const { canApprove, updateCanApprove } = createSubject();

    await updateCanApprove();

    expect(canApprove.value).toBe(true);
  });

  it('returns undefined when the strategy has no appended page', async () => {
    const { isAppendedPageEdited } = createSubject();

    await expect(isAppendedPageEdited()).resolves.toBeUndefined();
    expect(getAnnotations).not.toHaveBeenCalled();
  });

  it('treats a content editor save as editing the appended page', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 3,
    } as unknown as Instance;
    strategy = {
      getAppendedPageIndex: () => 2,
    } as unknown as AnyPDFViewerStrategy;
    hasContentEditorSave = true;
    const { isAppendedPageEdited } = createSubject();

    await expect(isAppendedPageEdited()).resolves.toBe(true);
    expect(getAnnotations).not.toHaveBeenCalled();
  });

  it('detects user annotations on the appended page', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 3,
    } as unknown as Instance;
    strategy = {
      getAppendedPageIndex: () => 2,
    } as unknown as AnyPDFViewerStrategy;
    getAnnotations.mockResolvedValue(
      createAnnotations([new WidgetAnnotation(), new TextAnnotation()])
    );
    const { isAppendedPageEdited } = createSubject();

    await expect(isAppendedPageEdited()).resolves.toBe(true);
    expect(getAnnotations).toHaveBeenCalledWith(2);
  });

  it('ignores widget and link annotations on the appended page', async () => {
    instance = {
      getAnnotations,
      totalPageCount: 3,
    } as unknown as Instance;
    strategy = {
      getAppendedPageIndex: () => 2,
    } as unknown as AnyPDFViewerStrategy;
    getAnnotations.mockResolvedValue(
      createAnnotations([new WidgetAnnotation(), new LinkAnnotation()])
    );
    const { isAppendedPageEdited } = createSubject();

    await expect(isAppendedPageEdited()).resolves.toBe(false);
  });

  it('registers and removes stable annotation event handlers', () => {
    const onContentEditorSave = vi.fn();
    const onAnnotationsChanged = vi.fn();
    const { registerEventListeners, unregisterEventListeners } =
      createSubject();

    registerEventListeners({
      onAnnotationsChanged,
      onContentEditorSave,
    });

    expect(addEventListener).toHaveBeenCalledTimes(4);
    expect(addEventListener).toHaveBeenCalledWith(
      'annotations.create',
      expect.any(Function)
    );
    expect(addEventListener).toHaveBeenCalledWith(
      'annotations.update',
      expect.any(Function)
    );
    expect(addEventListener).toHaveBeenCalledWith(
      'annotations.delete',
      expect.any(Function)
    );
    expect(addEventListener).toHaveBeenCalledWith(
      'document.change',
      expect.any(Function)
    );

    const documentChangeHandler = addEventListener.mock.calls.find(
      ([eventName]) => eventName === 'document.change'
    )?.[1] as (operations: Array<{ type: string }>) => void;
    documentChangeHandler([{ type: 'contentEditorSave' }]);

    expect(onContentEditorSave).toHaveBeenCalledTimes(1);
    const getHandler = (eventName: string) =>
      addEventListener.mock.calls.find(([name]) => name === eventName)?.[1] as (
        annotations: ReturnType<typeof createIdList>
      ) => void;
    getHandler('annotations.create')(createIdList(['a', 'b']));
    getHandler('annotations.update')(createIdList(['c']));
    getHandler('annotations.delete')(createIdList(['d']));

    expect(onAnnotationsChanged).toHaveBeenCalledTimes(3);
    expect(onAnnotationsChanged).toHaveBeenNthCalledWith(1, {
      type: 'create',
      annotationIds: ['a', 'b'],
    });
    expect(onAnnotationsChanged).toHaveBeenNthCalledWith(2, {
      type: 'update',
      annotationIds: ['c'],
    });
    expect(onAnnotationsChanged).toHaveBeenNthCalledWith(3, {
      type: 'delete',
      annotationIds: ['d'],
    });

    unregisterEventListeners();

    expect(removeEventListener).toHaveBeenCalledTimes(4);
    expect(removeEventListener).toHaveBeenCalledWith(
      'annotations.create',
      addEventListener.mock.calls[0][1]
    );
    expect(removeEventListener).toHaveBeenCalledWith(
      'document.change',
      documentChangeHandler
    );
  });

  it('replaces existing listeners when registering again', () => {
    const firstHandler = vi.fn();
    const secondHandler = vi.fn();
    const { registerEventListeners } = createSubject();

    registerEventListeners({ onContentEditorSave: firstHandler });
    registerEventListeners({ onContentEditorSave: secondHandler });

    expect(removeEventListener).toHaveBeenCalledTimes(4);
    expect(addEventListener).toHaveBeenCalledTimes(8);
  });

  it('disposes listeners and tracked pending operations once', async () => {
    const pendingOperation = { dispose: vi.fn().mockResolvedValue(undefined) };
    const completedOperation = {
      dispose: vi.fn().mockResolvedValue(undefined),
    };
    const { dispose, registerEventListeners, trackPendingOperation } =
      createSubject();
    registerEventListeners({ onContentEditorSave: vi.fn() });
    trackPendingOperation(pendingOperation);
    const stopTrackingCompletedOperation =
      trackPendingOperation(completedOperation);
    stopTrackingCompletedOperation();

    await dispose();
    await dispose();

    expect(removeEventListener).toHaveBeenCalledTimes(4);
    expect(pendingOperation.dispose).toHaveBeenCalledTimes(1);
    expect(completedOperation.dispose).not.toHaveBeenCalled();
  });

  it('surfaces pending operation disposal failures', async () => {
    const failure = new Error('pending save failed');
    const { dispose, trackPendingOperation } = createSubject();
    trackPendingOperation({
      dispose: vi.fn().mockRejectedValue(failure),
    });

    await expect(dispose()).rejects.toEqual(
      new AggregateError(
        [failure],
        'Failed to dispose pending annotation operations.'
      )
    );
  });
});
