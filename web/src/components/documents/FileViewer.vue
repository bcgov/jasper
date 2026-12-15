<template>
  <v-progress-linear v-if="loading" indeterminate />
  <v-skeleton-loader v-if="loading" :loading="loading" type="ossein" />
  <v-row class="py-12" v-if="emptyStore">
    <v-col>
      <p class="text-center mx-auto">No documents available to display.</p>
    </v-col>
  </v-row>
  <v-row class="py-12" v-if="loadErrorMessage">
    <v-col cols="12" md="8" class="mx-auto">
      <v-alert type="error" border="start" data-testid="viewer-load-error">
        {{ loadErrorMessage }}
      </v-alert>
    </v-col>
  </v-row>

  <ReviewModal
    v-model="showReviewModal"
    :can-approve="canApprove"
    :review-order="reviewOrder"
  />
  <div
    v-show="!emptyStore && !loadErrorMessage"
    ref="viewerContainer"
    class="pdf-container"
  />
</template>

<script setup lang="ts">
  import type { OrderService } from '@/services';
  import { useCommonStore } from '@/stores';
  import type { OrderReview } from '@/types';
  import { OrderReviewStatus } from '@/types/common';
  import { arrayBufferToBase64 } from '@/utils/utils';
  import axios from 'axios';
  import type { ContentEditing, ToolbarItem } from '@nutrient-sdk/viewer';
  import NutrientViewer from '@nutrient-sdk/viewer';
  import {
    computed,
    defineProps,
    inject,
    onMounted,
    onUnmounted,
    ref,
  } from 'vue';
  import { useRoute } from 'vue-router';
  import { useDocumentAnnotationState } from '@/composables/useDocumentAnnotationState';
  import { useNutrientViewer } from '@/composables/useNutrientViewer';
  import ReviewModal from './ReviewModal.vue';
  import type { AnyPDFViewerStrategy } from './strategies/PDFStrategyFactory';
  import type {
    EmbeddedOutlineAwarePDFViewerStrategy,
    OutlineItem,
    PDFViewerInformationContext,
    PDFViewerToolbarContext,
  } from './strategies/PDFViewerTypes';

  // Props for the generic component
  interface Props<
    TStrategy extends AnyPDFViewerStrategy = AnyPDFViewerStrategy,
  > {
    strategy: TStrategy;
  }

  const props = defineProps<Props>();
  const route = useRoute();
  const commonStore = useCommonStore();
  const loading = ref(false);
  const emptyStore = ref(false);
  const loadErrorMessage = ref('');
  const showReviewModal = ref(false);
  const sessionId = computed(() => {
    const value = route.query.sessionId;

    return typeof value === 'string' && value.length > 0 ? value : undefined;
  });
  const nutrientViewer = NutrientViewer;

  const orderService = inject<OrderService>('orderService');
  if (!orderService) {
    throw new Error('Service(s) is undefined.');
  }

  let hasContentEditorSave = false;
  let conversionController: AbortController | undefined;
  let isUnmounted = false;

  // Content editor fallback font. Some embedded fonts only have a subset of
  // glyphs, so unsupported chars show up as tofu boxes. Using Work Sans here
  // since it's already bundled (see fonts.css) and content editing needs
  // fonts passed in via customFonts - dynamic font loading doesn't work for it.
  const contentEditingFallbackFonts = [
    new NutrientViewer.Font({
      name: 'WorkSans-Medium.ttf',
      callback: (fontFileName) =>
        fetch(`${import.meta.env.BASE_URL}styles/${fontFileName}`).then(
          (response) => {
            if (response.status === 200) {
              return response.blob();
            }
            throw new Error(`Failed to load font: ${fontFileName}`);
          }
        ),
    }),
  ];

  // Force Work Sans for Arial (subset or not) - Nutrient's own Arial is
  // missing glyphs too. Other fonts untouched.
  const contentEditingFontMatcher: ContentEditing.FontMatcher = (
    match,
    fontInfo,
    availableFonts
  ) => {
    const isSubsetFont = Boolean(fontInfo.subsetInfo);
    const originalFontName =
      fontInfo.subsetInfo?.demangledName ?? fontInfo.name;
    const isArial = [originalFontName, match].some((name) =>
      name?.toLowerCase().includes('arial')
    );

    if (!isSubsetFont && !isArial) {
      return undefined;
    }

    const fallback = availableFonts.find((font) =>
      font.family?.toLowerCase().includes('work sans')
    );

    return fallback ? { font: fallback, size: fontInfo.fontSize } : undefined;
  };

  const viewerLifecycle = useNutrientViewer({
    nutrientViewer,
    configuration: {
      licenseKey: commonStore.appInfo?.nutrientFeLicenseKey ?? '',
      useCDN: true,
      styleSheets: [`${import.meta.env.BASE_URL}styles/nutrient-toolbar.css`],
      customFonts: contentEditingFallbackFonts,
      contentEditingFontMatcher,
    },
  });
  const {
    dispose: disposeViewer,
    getInstance,
    loadViewer,
    registerDisposer,
    requireInstance,
    viewerContainer,
  } = viewerLifecycle;
  const annotationState = useDocumentAnnotationState({
    getInstance,
    getStrategy: () => props.strategy,
    nutrientViewer,
    hasContentEditorSave: () => hasContentEditorSave,
  });
  const {
    canApprove,
    dispose: disposeAnnotationState,
    isAppendedPageEdited,
    registerEventListeners,
    updateCanApprove,
  } = annotationState;
  registerDisposer(disposeAnnotationState);

  const loadNutrient = async () => {
    loading.value = true;
    emptyStore.value = false;
    loadErrorMessage.value = '';

    if (!props.strategy.hasData(sessionId.value)) {
      loading.value = false;
      emptyStore.value = true;
      return;
    }

    try {
      // Follow the strategy pattern workflow
      const rawData = props.strategy.getRawData(sessionId.value);
      const processedData = props.strategy.processDataForAPI(rawData);
      conversionController = new AbortController();
      const pdfPromise = props.strategy.generatePDF(
        processedData,
        conversionController.signal
      );

      const [apiResponse] = await Promise.all([
        pdfPromise,
        props.strategy.initialize?.(),
      ]);

      if (isUnmounted) return;

      const base64Pdf = props.strategy.extractBase64PDF(apiResponse);

      const instance = await loadViewer(
        `data:application/pdf;base64,${base64Pdf}`
      );
      if (!instance) return;

      // Default the built-in line tool's stroke color to red instead of blue.
      instance.setAnnotationPresets((presets) => ({
        ...presets,
        line: {
          ...presets.line,
          strokeColor: nutrientViewer.Color.RED,
        },
        text: {
          ...presets.text,
          font: 'Calibri',
          fontSize: 14,
        },
      }));

      await applyDocumentOutline(rawData, apiResponse);

      instance.setViewState((viewState) =>
        viewState
          .set('sidebarMode', nutrientViewer.SidebarMode.DOCUMENT_OUTLINE)
          .set('keepSelectedTool', true)
      );

      addCustomToolbarItems(rawData);

      registerEventListeners(() => {
        hasContentEditorSave = true;

        // Saving a content edit resets the sidebar to the PDF's raw embedded outline; reapply ours.
        void applyDocumentOutline(rawData, apiResponse).catch((error) => {
          console.warn(
            'Failed to reapply document outline after content editing save:',
            error
          );
        });
      });

      // Check if document can be approved initially
      await updateCanApprove();
      loading.value = false;
    } catch (error) {
      if (isUnmounted || axios.isCancel(error)) return;
      console.error('Error loading PDF:', error);
      loading.value = false;
      emptyStore.value = false;
      loadErrorMessage.value =
        props.strategy.getLoadErrorMessage?.(error) ??
        'The document could not be loaded. Please try again.';
    }
  };

  const createNutrientOutline = (outlineData: OutlineItem[]): any => {
    return nutrientViewer.Immutable.List(
      outlineData.map((item) => createOutlineElement(item))
    );
  };

  // Applies our curated outline. Re-run after content editing saves, since
  // saving resets the sidebar to the PDF's raw embedded outline.
  const applyDocumentOutline = async (
    rawData: unknown,
    apiResponse: unknown
  ): Promise<void> => {
    const instance = requireInstance();

    if (supportsEmbeddedOutline(props.strategy)) {
      const outline = props.strategy.createOutlineWithEmbeddedOutline(
        rawData,
        apiResponse,
        await getEmbeddedOutline()
      );

      if (outline?.length) {
        const nutrientOutline = createNutrientOutline(outline);
        await instance.setDocumentOutline(nutrientOutline);
      }
    } else {
      const outline = props.strategy.createOutline(rawData, apiResponse) ?? [];
      const nutrientOutline = createNutrientOutline(outline);
      await instance.setDocumentOutline(nutrientOutline);
    }
  };

  const resolveInformationContext = (
    rawData: unknown
  ): PDFViewerInformationContext | undefined => {
    const strategyContext = props.strategy.resolveInformationContext?.(rawData);

    if (strategyContext) {
      return strategyContext;
    }

    for (const item of getKnownRawItems(rawData)) {
      const itemContext = resolveInformationContextFromItem(item);

      if (itemContext) {
        return itemContext;
      }
    }

    return undefined;
  };

  const getKnownRawItems = (rawData: unknown): unknown[] => {
    if (Array.isArray(rawData)) {
      return rawData;
    }

    if (!isRecord(rawData)) {
      return [];
    }

    return Object.values(rawData).flatMap((value) => {
      if (Array.isArray(value)) {
        return value;
      }

      if (!isRecord(value)) {
        return [];
      }

      return Object.values(value).flatMap((nestedValue) =>
        Array.isArray(nestedValue) ? nestedValue : []
      );
    });
  };

  const resolveInformationContextFromItem = (
    item: unknown
  ): PDFViewerInformationContext | undefined => {
    if (!isRecord(item)) {
      return undefined;
    }

    const physicalFileId = getString(item.physicalFileId);
    const request = item.request;
    const requestData = isRecord(request) ? request.data : undefined;

    if (physicalFileId && isRecord(requestData)) {
      return {
        physicalFileId,
        isCriminal: requestData.isCriminal === true,
      };
    }

    const appearance = item.appearance;
    if (isRecord(appearance)) {
      const appearanceFileId =
        physicalFileId || getString(appearance.physicalFileId);

      if (appearanceFileId) {
        return {
          physicalFileId: appearanceFileId,
          isCriminal: true,
        };
      }
    }

    const labels = item.labels;
    if (physicalFileId && isRecord(labels)) {
      return {
        physicalFileId,
        isCriminal: getString(labels.isCriminal)?.toLowerCase() === 'true',
      };
    }

    return undefined;
  };

  const isRecord = (value: unknown): value is Record<string, unknown> =>
    typeof value === 'object' && value !== null;

  const getString = (value: unknown): string | undefined =>
    typeof value === 'string' && value.length > 0 ? value : undefined;

  const supportsEmbeddedOutline = (
    strategy: AnyPDFViewerStrategy
  ): strategy is AnyPDFViewerStrategy &
    EmbeddedOutlineAwarePDFViewerStrategy<unknown, unknown> => {
    return (
      typeof (strategy as { createOutlineWithEmbeddedOutline?: unknown })
        .createOutlineWithEmbeddedOutline === 'function'
    );
  };

  const getEmbeddedOutline = async (): Promise<OutlineItem[] | undefined> => {
    const instance = requireInstance();

    if (typeof instance.getDocumentOutline !== 'function') {
      console.warn(
        'Embedded outline API is unavailable; continuing without embedded outline.'
      );
      return undefined;
    }

    try {
      const embeddedOutline = await instance.getDocumentOutline();
      const outlineItems = convertOutlineListToItems(embeddedOutline);

      return outlineItems.length > 0 ? outlineItems : undefined;
    } catch (error) {
      console.warn(
        'Failed to extract embedded outline; continuing without embedded outline.',
        error
      );
      return undefined;
    }
  };

  const convertOutlineListToItems = (outlineList: any): OutlineItem[] => {
    const outlineElements = Array.isArray(outlineList)
      ? outlineList
      : (outlineList?.toArray?.() ?? Array.from(outlineList ?? []));

    return outlineElements.map((element: any) =>
      convertOutlineElementToItem(element)
    );
  };

  const convertOutlineElementToItem = (element: any): OutlineItem => {
    if (!element || typeof element.title !== 'string') {
      throw new TypeError('Embedded outline element is malformed.');
    }

    const childItems = convertOutlineListToItems(element.children);
    const actionPageIndex = element.action?.pageIndex;

    return {
      title: element.title,
      pageIndex:
        typeof actionPageIndex === 'number' ? actionPageIndex : undefined,
      isExpanded: element.isExpanded,
      children: childItems.length > 0 ? childItems : undefined,
    };
  };

  const createOutlineElement = (item: OutlineItem): any => {
    const baseElement = {
      title: item.title,
      action: createOutlineAction(item.pageIndex),
      isExpanded: true,
    };

    if (item.children?.length) {
      return new nutrientViewer.OutlineElement({
        ...baseElement,
        children: nutrientViewer.Immutable.List(
          item.children.map((child) => createOutlineElement(child))
        ),
      });
    }

    return new nutrientViewer.OutlineElement(baseElement);
  };

  const createOutlineAction = (pageIndex: number | undefined): any => {
    if (pageIndex === undefined) {
      return undefined;
    }

    return new nutrientViewer.Actions.GoToAction({ pageIndex });
  };

  const reviewOrder = async (orderReview: OrderReview) => {
    if (!props.strategy.reviewOrder) {
      return;
    }

    // If the user 'submitted' the Order and did not upload a supporting document, export the flattened PDF
    if (
      (orderReview.status === OrderReviewStatus.Approved ||
        orderReview.status === OrderReviewStatus.OrderMade) &&
      !orderReview.supportingDocumentData
    ) {
      const instance = requireInstance();
      const arrayBuffer = await instance.exportPDF({ flatten: true });
      orderReview.documentData = arrayBufferToBase64(arrayBuffer);
      orderReview.isAppendedPageDirty = await isAppendedPageEdited();
    }
    await props.strategy.reviewOrder(orderReview);
  };

  const addCustomToolbarItems = (rawData: unknown) => {
    const instance = requireInstance();
    const context: PDFViewerToolbarContext = {
      instance,
      nutrientViewer,
      rawData,
      resolveInformationContext,
      openReviewModal: () => {
        showReviewModal.value = true;
      },
      updateCanApprove,
    };

    instance.setToolbarItems((items: ToolbarItem[]) => {
      // Add custom toolbar items based on the strategy and context
      const allItems =
        props.strategy.setToolbarItems?.(items, context) ?? items;

      return arrangeToolbarItems(allItems);
    });
  };

  onMounted(() => {
    void loadNutrient();
  });

  onUnmounted(() => {
    isUnmounted = true;
    conversionController?.abort();
    const strategy = props.strategy;
    const currentSessionId = sessionId.value;

    void disposeViewer()
      .catch((error) => {
        console.error('Error disposing PDF viewer:', error);
      })
      .finally(() => {
        strategy.cleanup?.(currentSessionId);
      });
  });

  const arrangeToolbarItems = (allItems: ToolbarItem[]): ToolbarItem[] => {
    // Desired order of default toolbar items
    const desiredTypes: ToolbarItem['type'][] = [
      'line',
      'arrow',
      'rectangle',
      'ellipse',
      'polygon',
      'cloudy-polygon',
      'polyline',
      'ink',
      'highlighter',
      'text-highlighter',
      'ink-eraser',
      'content-editor',
      'search',
      'export-pdf',
    ];

    // Create the ordered block, preserving existing items and adding missing ones.
    const desiredTypeSet = new Set(desiredTypes);
    const desiredItems: ToolbarItem[] = desiredTypes.map(
      (type) => allItems.find((item) => item.type === type) ?? { type }
    );

    // Keep the remaining items (those not part of the block) in their original order.
    const remainingItems = allItems.filter(
      (item) => !desiredTypeSet.has(item.type)
    );

    // Insert the sequence just after the text tool (or append if absent).
    const textIndex = remainingItems.findIndex((item) => item.type === 'text');
    const insertAt = textIndex === -1 ? remainingItems.length : textIndex + 1;

    return [
      ...remainingItems.slice(0, insertAt),
      ...desiredItems,
      ...remainingItems.slice(insertAt),
    ];
  };
</script>

<style scoped>
  .pdf-container {
    width: 100%;
    height: 90vh;
  }
  .v-skeleton-loader {
    height: 100%;
  }
</style>
