import FileViewer from '@/components/documents/FileViewer.vue';
import type { AnnotationSaveStatus } from '@/composables/useAnnotationPersistence';
import { useAnnotationPersistence } from '@/composables/useAnnotationPersistence';
import { useDocumentAnnotationState } from '@/composables/useDocumentAnnotationState';
import { useCommonStore, useSnackbarStore } from '@/stores';
import { CustomAPIError } from '@/types/ApiResponse';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Ref } from 'vue';
import { ref, toRaw } from 'vue';
import {
  createMemoryHistory,
  createRouter,
  Router,
  RouteRecordRaw,
} from 'vue-router';

const nutrientViewerMock = vi.hoisted(() => ({}) as any);
const annotationStateMocks = vi.hoisted(() => ({
  dispose: vi.fn(),
  registerEventListeners: vi.fn(),
  unregisterEventListeners: vi.fn(),
  updateCanApprove: vi.fn(),
  isAppendedPageEdited: vi.fn(),
}));
const annotationPersistenceMocks = vi.hoisted(() => ({
  dispose: vi.fn(),
  flush: vi.fn(),
  loadSavedAnnotations: vi.fn(),
  retry: vi.fn(),
  saveError: undefined as unknown as Ref<unknown>,
  saveStatus: undefined as unknown as Ref<AnnotationSaveStatus>,
  scheduleSave: vi.fn(),
}));

vi.mock('@nutrient-sdk/viewer', () => ({ default: nutrientViewerMock }));

vi.mock('@/composables/useDocumentAnnotationState', async () => {
  const { ref } = await vi.importActual<typeof import('vue')>('vue');

  return {
    useDocumentAnnotationState: vi.fn(() => ({
      canApprove: ref(false),
      dispose: annotationStateMocks.dispose,
      registerEventListeners: annotationStateMocks.registerEventListeners,
      unregisterEventListeners: annotationStateMocks.unregisterEventListeners,
      updateCanApprove: annotationStateMocks.updateCanApprove,
      isAppendedPageEdited: annotationStateMocks.isAppendedPageEdited,
    })),
  };
});

vi.mock('@/composables/useAnnotationPersistence', () => ({
  useAnnotationPersistence: vi.fn(() => annotationPersistenceMocks),
}));

vi.mock('@/stores', () => ({
  useCommonStore: vi.fn(),
  useSnackbarStore: vi.fn(),
}));

vi.mock('@/components/documents/ReviewModal.vue', () => ({
  default: {
    name: 'ReviewModal',
    props: ['modelValue', 'canApprove', 'reviewOrder'],
    template: '<div />',
  },
}));

const mockedUseCommonStore = vi.mocked(useCommonStore);
const mockedUseSnackbarStore = vi.mocked(useSnackbarStore);
const mockedUseDocumentAnnotationState = vi.mocked(useDocumentAnnotationState);
const mockedUseAnnotationPersistence = vi.mocked(useAnnotationPersistence);

const routes: RouteRecordRaw[] = [
  {
    path: '/',
    component: { template: '<div />' },
  },
];

describe('FileViewer.vue', () => {
  const warnSpy = vi.spyOn(console, 'warn').mockImplementation(() => {});
  const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
  let toolbarItems: any[] = [];
  const mockInstance = {
    getDocumentOutline: vi.fn(),
    setDocumentOutline: vi.fn(),
    setViewState: vi.fn((callback) => {
      const viewState = { set: vi.fn(() => viewState) };
      return callback(viewState);
    }),
    setToolbarItems: vi.fn((callback) => {
      toolbarItems = callback([]);
      return toolbarItems;
    }),
    setAnnotationPresets: vi.fn((callback) => callback({})),
    addEventListener: vi.fn(),
    exportPDF: vi.fn(),
    getAnnotations: vi.fn().mockResolvedValue({
      filter: () => ({ size: 0 }),
    }),
    totalPageCount: 0,
  };

  const mockOrderService = {};
  const mockArtifactService = {};
  const snackbarStore = {
    showSnackbar: vi.fn(),
  };

  const createRouterForQuery = async (
    query: Record<string, string> = {}
  ): Promise<Router> => {
    const queryString = new URLSearchParams(query).toString();
    globalThis.history.replaceState(
      {},
      '',
      queryString ? `/?${queryString}` : '/'
    );

    const router = createRouter({
      history: createMemoryHistory(),
      routes,
    });

    await router.push({ path: '/', query });
    await router.isReady();

    return router;
  };

  const mountViewer = async (
    strategy: any,
    query: Record<string, string> = {}
  ) => {
    const router = await createRouterForQuery(query);

    const wrapper = mount(FileViewer, {
      props: { strategy },
      global: {
        plugins: [router],
        provide: {
          artifactService: mockArtifactService,
          orderService: mockOrderService,
        },
      },
    });

    await flushPromises();

    return wrapper;
  };

  beforeEach(() => {
    mockedUseCommonStore.mockReturnValue({
      appInfo: { nutrientFeLicenseKey: 'license-key' },
    } as ReturnType<typeof useCommonStore>);
    mockedUseSnackbarStore.mockReturnValue(
      snackbarStore as unknown as ReturnType<typeof useSnackbarStore>
    );

    mockInstance.setDocumentOutline.mockClear();
    mockInstance.setViewState.mockClear();
    mockInstance.setToolbarItems.mockClear();
    mockInstance.setAnnotationPresets.mockClear();
    mockInstance.addEventListener.mockClear();
    mockInstance.getAnnotations.mockClear();
    mockInstance.getAnnotations.mockResolvedValue({
      filter: () => ({ size: 0 }),
    });
    mockInstance.exportPDF.mockClear();
    mockInstance.totalPageCount = 0;
    mockInstance.getDocumentOutline.mockReset();
    mockInstance.getDocumentOutline.mockResolvedValue([]);
    mockedUseDocumentAnnotationState.mockClear();
    mockedUseAnnotationPersistence.mockClear();
    annotationStateMocks.dispose.mockReset();
    annotationStateMocks.dispose.mockResolvedValue(undefined);
    annotationStateMocks.updateCanApprove.mockReset();
    annotationStateMocks.updateCanApprove.mockResolvedValue(undefined);
    annotationStateMocks.registerEventListeners.mockReset();
    annotationStateMocks.unregisterEventListeners.mockReset();
    annotationStateMocks.isAppendedPageEdited.mockReset();
    annotationStateMocks.isAppendedPageEdited.mockResolvedValue(undefined);
    annotationPersistenceMocks.dispose.mockReset();
    annotationPersistenceMocks.dispose.mockResolvedValue(undefined);
    annotationPersistenceMocks.flush.mockReset();
    annotationPersistenceMocks.flush.mockResolvedValue(undefined);
    annotationPersistenceMocks.loadSavedAnnotations.mockReset();
    annotationPersistenceMocks.loadSavedAnnotations.mockResolvedValue(
      undefined
    );
    annotationPersistenceMocks.retry.mockReset();
    annotationPersistenceMocks.retry.mockResolvedValue(undefined);
    annotationPersistenceMocks.saveError = ref();
    annotationPersistenceMocks.saveStatus = ref('idle');
    annotationPersistenceMocks.scheduleSave.mockReset();
    snackbarStore.showSnackbar.mockReset();
    warnSpy.mockClear();
    errorSpy.mockClear();
    toolbarItems = [];
    vi.spyOn(window, 'open').mockImplementation(() => null);

    Object.assign(nutrientViewerMock, {
      load: vi.fn().mockResolvedValue(mockInstance),
      preloadWorker: vi.fn().mockResolvedValue(undefined),
      unload: vi.fn(),
      SidebarMode: { DOCUMENT_OUTLINE: 'DOCUMENT_OUTLINE' },
      Color: { RED: 'RED' },
      Font: class {
        constructor(public readonly config: unknown) {}
      },
      Actions: {
        GoToAction: class {
          constructor(public readonly config: unknown) {}
        },
      },
      OutlineElement: class {
        constructor(public readonly config: unknown) {}
      },
      Annotations: {
        ImageAnnotation: class {
          constructor(config: Record<string, unknown>) {
            Object.assign(this, config);
          }
        },
      },
      Immutable: {
        List: (items: unknown[]) => items,
      },
    });
  });

  it('keeps viewer strategy calls isolated across multiple mounts', async () => {
    const firstStrategy = {
      hasData: vi.fn(() => true),
      getRawData: vi.fn(() => [{ fileName: 'session-a.pdf' }]),
      processDataForAPI: vi.fn((rawData: unknown) => rawData),
      generatePDF: vi.fn().mockResolvedValue({
        base64Pdf: 'base64pdf-a',
        pageRanges: [{ start: 0, end: 1 }],
      }),
      extractBase64PDF: (apiResponse: { base64Pdf: string }) =>
        apiResponse.base64Pdf,
      extractPageRanges: () => [{ start: 0, end: 1 }],
      createOutline: vi.fn().mockReturnValue([]),
      cleanup: vi.fn(),
    };

    const firstWrapper = await mountViewer(firstStrategy, {
      sessionId: 'session-a',
    });
    firstWrapper.unmount();
    await flushPromises();

    expect(firstStrategy.hasData).toHaveBeenCalledOnce();
    expect(firstStrategy.getRawData).toHaveBeenCalledOnce();
    expect(firstStrategy.processDataForAPI).toHaveBeenCalledWith([
      { fileName: 'session-a.pdf' },
    ]);
    expect(firstStrategy.createOutline).toHaveBeenCalledWith(
      [{ fileName: 'session-a.pdf' }],
      { base64Pdf: 'base64pdf-a', pageRanges: [{ start: 0, end: 1 }] }
    );
    expect(firstStrategy.cleanup).toHaveBeenCalledOnce();

    const secondStrategy = {
      hasData: vi.fn(() => true),
      getRawData: vi.fn(() => [{ fileName: 'session-b.pdf' }]),
      processDataForAPI: vi.fn((rawData: unknown) => rawData),
      generatePDF: vi.fn().mockResolvedValue({
        base64Pdf: 'base64pdf-b',
        pageRanges: [{ start: 1, end: 2 }],
      }),
      extractBase64PDF: (apiResponse: { base64Pdf: string }) =>
        apiResponse.base64Pdf,
      extractPageRanges: () => [{ start: 1, end: 2 }],
      createOutline: vi.fn().mockReturnValue([]),
      cleanup: vi.fn(),
    };

    const secondWrapper = await mountViewer(secondStrategy, {
      sessionId: 'session-b',
    });
    secondWrapper.unmount();
    await flushPromises();

    expect(secondStrategy.hasData).toHaveBeenCalledOnce();
    expect(secondStrategy.getRawData).toHaveBeenCalledOnce();
    expect(secondStrategy.processDataForAPI).toHaveBeenCalledWith([
      { fileName: 'session-b.pdf' },
    ]);
    expect(secondStrategy.createOutline).toHaveBeenCalledWith(
      [{ fileName: 'session-b.pdf' }],
      { base64Pdf: 'base64pdf-b', pageRanges: [{ start: 1, end: 2 }] }
    );
    expect(secondStrategy.cleanup).toHaveBeenCalledOnce();
  });

  const createBaseStrategy = (
    rawData: unknown,
    overrides: Record<string, unknown> = {}
  ) => ({
    hasData: () => true,
    getRawData: () => rawData,
    processDataForAPI: (data: unknown) => data,
    generatePDF: vi.fn().mockResolvedValue({
      base64Pdf: 'base64pdf',
      pageRanges: [{ start: 0, end: 1 }],
    }),
    extractBase64PDF: (apiResponse: { base64Pdf: string }) =>
      apiResponse.base64Pdf,
    extractPageRanges: () => [{ start: 0, end: 1 }],
    createOutline: () => [],
    cleanup: vi.fn(),
    ...overrides,
  });

  it.each([
    'DOCUMENT_FORMAT_UNSUPPORTED',
    'DOCUMENT_CONVERSION_FAILED',
    'DOCUMENT_SIZE_LIMIT_EXCEEDED',
    'DOCUMENT_CONVERSION_TIMEOUT',
  ])(
    'shows the conversion message for transitory error code %s',
    async (code) => {
      const strategy = createBaseStrategy([{ fileName: 'document.docx' }], {
        getLoadErrorMessage: () =>
          'This document format could not be converted for viewing.',
        generatePDF: vi.fn().mockRejectedValue(
          new CustomAPIError('conversion failed', {
            isAxiosError: true,
            response: { status: 422, data: { code } },
          })
        ),
      });

      const wrapper = await mountViewer(strategy);
      const alert = wrapper.find('[data-testid="viewer-load-error"]');

      expect(alert.exists()).toBe(true);
      expect(alert.text()).toContain(
        'This document format could not be converted for viewing.'
      );
      expect(wrapper.text()).not.toContain(
        'No documents available to display.'
      );
    }
  );

  it('shows a generic message for a conversion status outside transitory viewing', async () => {
    const strategy = createBaseStrategy([{ fileName: 'document.pdf' }], {
      generatePDF: vi.fn().mockRejectedValue(
        new CustomAPIError('request failed', {
          isAxiosError: true,
          response: {
            status: 422,
            data: { code: 'DOCUMENT_CONVERSION_FAILED' },
          },
        })
      ),
    });

    const wrapper = await mountViewer(strategy);

    expect(wrapper.find('[data-testid="viewer-load-error"]').text()).toContain(
      'The document could not be loaded. Please try again.'
    );
  });

  it('shows a visible generic message for an unexpected viewer failure', async () => {
    const strategy = createBaseStrategy([{ fileName: 'document.pdf' }], {
      generatePDF: vi.fn().mockRejectedValue(new Error('network failure')),
    });

    const wrapper = await mountViewer(strategy);

    expect(wrapper.find('[data-testid="viewer-load-error"]').text()).toContain(
      'The document could not be loaded. Please try again.'
    );
    expect(wrapper.text()).not.toContain('No documents available to display.');
  });

  it('delegates toolbar construction to the strategy with a viewer context', async () => {
    const rawData = [{ fileName: 'doc.pdf' }];
    const setToolbarItems = vi.fn(
      (items: unknown[], _context: unknown) => items
    );
    const strategy = createBaseStrategy(rawData, { setToolbarItems });

    await mountViewer(strategy);

    expect(setToolbarItems).toHaveBeenCalledTimes(1);
    const context = setToolbarItems.mock.calls[0][1] as Record<string, unknown>;
    expect(context.instance).toBe(mockInstance);
    expect(context.nutrientViewer).toBe(nutrientViewerMock);
    expect(context.rawData).toEqual(rawData);
    expect(typeof context.resolveInformationContext).toBe('function');
    expect(typeof context.openReviewModal).toBe('function');
    expect(typeof context.updateCanApprove).toBe('function');
  });

  it('opens the review modal when the toolbar context requests it', async () => {
    let capturedContext: any;
    const strategy = createBaseStrategy([{ fileName: 'doc.pdf' }], {
      setToolbarItems: (items: unknown[], context: unknown) => {
        capturedContext = context;
        return items;
      },
    });

    const wrapper = await mountViewer(strategy);

    expect(
      wrapper.findComponent({ name: 'ReviewModal' }).props('modelValue')
    ).toBe(false);

    capturedContext.openReviewModal();
    await flushPromises();

    expect(
      wrapper.findComponent({ name: 'ReviewModal' }).props('modelValue')
    ).toBe(true);
  });

  it('resolves information context from flat StoreDocument raw data', async () => {
    const rawData = [
      {
        physicalFileId: 'civil-file-123',
        request: {
          data: {
            isCriminal: false,
          },
        },
      },
    ];
    let capturedContext: any;
    const strategy = createBaseStrategy(rawData, {
      setToolbarItems: (items: unknown[], context: unknown) => {
        capturedContext = context;
        return items;
      },
    });

    await mountViewer(strategy);

    expect(capturedContext.resolveInformationContext(rawData)).toEqual({
      physicalFileId: 'civil-file-123',
      isCriminal: false,
    });
  });

  it('resolves information context from criminal bundle raw data', async () => {
    const rawData = [
      {
        appearance: {
          physicalFileId: 'criminal-file-123',
        },
      },
    ];
    let capturedContext: any;
    const strategy = createBaseStrategy(rawData, {
      setToolbarItems: (items: unknown[], context: unknown) => {
        capturedContext = context;
        return items;
      },
    });

    await mountViewer(strategy);

    expect(capturedContext.resolveInformationContext(rawData)).toEqual({
      physicalFileId: 'criminal-file-123',
      isCriminal: true,
    });
  });

  it('uses the mounted container and disposes annotation state before unload', async () => {
    const strategy = createBaseStrategy([{ fileName: 'doc.pdf' }]);
    const disposalOrder: string[] = [];
    annotationStateMocks.dispose.mockImplementation(async () => {
      disposalOrder.push('annotations');
    });
    annotationPersistenceMocks.dispose.mockImplementation(async () => {
      disposalOrder.push('persistence');
    });
    nutrientViewerMock.unload.mockImplementation(async () => {
      disposalOrder.push('viewer');
    });

    const wrapper = await mountViewer(strategy);

    expect(mockedUseDocumentAnnotationState).toHaveBeenCalledTimes(1);
    const options = mockedUseDocumentAnnotationState.mock.calls[0][0];
    expect(options.getInstance()).toBe(mockInstance);
    // Props wrap the strategy in a reactive proxy
    expect(toRaw(options.getStrategy())).toBe(strategy);
    expect(options.nutrientViewer).toBe(nutrientViewerMock);
    expect(options.hasContentEditorSave()).toBe(false);
    expect(nutrientViewerMock.load.mock.calls[0][0].container).toBe(
      wrapper.find('.pdf-container').element
    );
    expect(annotationStateMocks.updateCanApprove).toHaveBeenCalledTimes(1);
    expect(annotationStateMocks.registerEventListeners).toHaveBeenCalledTimes(
      1
    );
    expect(annotationStateMocks.registerEventListeners).toHaveBeenCalledWith(
      expect.objectContaining({
        onContentEditorSave: expect.any(Function),
        onAnnotationsChanged: undefined,
      })
    );

    wrapper.unmount();
    await flushPromises();

    expect(annotationStateMocks.dispose).toHaveBeenCalledTimes(1);
    expect(annotationPersistenceMocks.dispose).toHaveBeenCalledTimes(1);
    expect(nutrientViewerMock.unload).toHaveBeenCalledWith(mockInstance);
    expect(disposalOrder).toEqual(['annotations', 'persistence', 'viewer']);
  });

  it('hydrates and enables autosave for a single annotation document', async () => {
    const documentContext = {
      documentKey: 'civil-document:file-1:doc-1',
      sourceDocumentId: 'doc-1',
      documentHash: 'sha256:pdf',
      labels: {
        physicalFileId: 'file-1',
        division: 'Civil',
        courtClassCd: 'A',
      },
    };
    const instantJSON = {
      format: 'https://pspdfkit.com/instant-json/v1',
      annotations: [],
    };
    annotationPersistenceMocks.loadSavedAnnotations.mockResolvedValue(
      instantJSON
    );
    const strategy = createBaseStrategy([{ fileName: 'doc.pdf' }], {
      resolveAnnotationContext: vi.fn().mockResolvedValue({
        documents: [documentContext],
      }),
    });

    await mountViewer(strategy);

    expect(mockedUseAnnotationPersistence).toHaveBeenCalledWith({
      artifactService: mockArtifactService,
      getInstance: expect.any(Function),
    });
    expect(
      annotationPersistenceMocks.loadSavedAnnotations
    ).toHaveBeenCalledWith(documentContext);
    expect(nutrientViewerMock.load).toHaveBeenCalledWith(
      expect.objectContaining({ instantJSON })
    );
    const handlers =
      annotationStateMocks.registerEventListeners.mock.calls[0][0];
    handlers.onAnnotationsChanged();
    expect(annotationPersistenceMocks.scheduleSave).toHaveBeenCalledTimes(1);
  });

  it('shows a retryable annotation save failure notification', async () => {
    const wrapper = await mountViewer(
      createBaseStrategy([{ fileName: 'doc.pdf' }])
    );

    annotationPersistenceMocks.saveStatus.value = 'error';
    await wrapper.vm.$nextTick();

    expect(snackbarStore.showSnackbar).toHaveBeenCalledWith(
      'Your annotation changes could not be saved. Check your connection and try again.',
      'error',
      'Annotations not saved',
      -1,
      {
        label: 'Retry',
        onClick: expect.any(Function),
      }
    );

    const retryAction = snackbarStore.showSnackbar.mock.calls[0][4];
    retryAction.onClick();
    expect(annotationPersistenceMocks.retry).toHaveBeenCalledTimes(1);
  });

  it('keeps the viewer container measurable while the SDK is loading', async () => {
    let resolveViewer!: (instance: typeof mockInstance) => void;
    nutrientViewerMock.load.mockReturnValue(
      new Promise((resolve) => {
        resolveViewer = resolve;
      })
    );
    const strategy = createBaseStrategy([{ fileName: 'doc.pdf' }]);

    const wrapper = await mountViewer(strategy);
    const container = wrapper.find('.pdf-container').element as HTMLElement;

    expect(container.style.display).not.toBe('none');

    resolveViewer(mockInstance);
    await flushPromises();
    wrapper.unmount();
  });
});
