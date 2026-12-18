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
  <div v-show="!emptyStore && !loadErrorMessage" class="viewer-wrapper">
    <AnnotationSaveIndicator :status="annotationSaveStatus" />
    <div ref="viewerContainer" class="pdf-container" />
  </div>
</template>

<script setup lang="ts">
  import { useAnnotationPersistence } from '@/composables/useAnnotationPersistence';
  import { useDocumentAnnotationState } from '@/composables/useDocumentAnnotationState';
  import { useNutrientViewer } from '@/composables/useNutrientViewer';
  import type { ArtifactService, OrderService } from '@/services';
  import { useCommonStore, useSnackbarStore } from '@/stores';
  import type { OrderReview } from '@/types';
  import { OrderReviewStatus } from '@/types/common';
  import { arrayBufferToBase64 } from '@/utils/utils';
  import type { ToolbarItem } from '@nutrient-sdk/viewer';
  import NutrientViewer from '@nutrient-sdk/viewer';
  import axios from 'axios';
  import {
    computed,
    defineProps,
    inject,
    onMounted,
    onUnmounted,
    ref,
    watch,
  } from 'vue';
  import { useRoute } from 'vue-router';
  import ReviewModal from './ReviewModal.vue';
  import type { AnyPDFViewerStrategy } from './strategies/PDFStrategyFactory';
  import type { PDFViewerToolbarContext } from './strategies/PDFViewerTypes';
  import { resolveDocumentInformationContext } from './viewer/documentInformationContext';
  import { applyDocumentOutline } from './viewer/documentOutline';
  import { arrangeToolbarItems } from './viewer/documentToolbar';
  import {
    contentEditingFontMatcher,
    createContentEditingFallbackFonts,
  } from './viewer/documentViewerFonts';

  // Props for the generic component
  interface Props<
    TStrategy extends AnyPDFViewerStrategy = AnyPDFViewerStrategy,
  > {
    strategy: TStrategy;
  }

  const props = defineProps<Props>();
  const route = useRoute();
  const commonStore = useCommonStore();
  const snackbarStore = useSnackbarStore();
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
  const artifactService = inject<ArtifactService>('artifactService');
  if (!orderService || !artifactService) {
    throw new Error('Service(s) is undefined.');
  }

  let hasContentEditorSave = false;
  let conversionController: AbortController | undefined;
  let isUnmounted = false;
  const viewerLifecycle = useNutrientViewer({
    nutrientViewer,
    configuration: {
      licenseKey: commonStore.appInfo?.nutrientFeLicenseKey ?? '',
      useCDN: true,
      styleSheets: [`${import.meta.env.BASE_URL}styles/nutrient-toolbar.css`],
      customFonts: createContentEditingFallbackFonts(nutrientViewer),
      contentEditingFontMatcher,
    },
  });

  // Viewer lifecycle management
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

  const annotationPersistence = useAnnotationPersistence({
    artifactService,
    getInstance,
  });

  const {
    dispose: disposeAnnotationPersistence,
    loadSavedAnnotations,
    retry: retryAnnotationSave,
    saveStatus: annotationSaveStatus,
    scheduleSave: scheduleAnnotationSave,
  } = annotationPersistence;

  watch(annotationSaveStatus, (status) => {
    if (status !== 'error') {
      return;
    }

    snackbarStore.showSnackbar(
      'Your annotation changes could not be saved. Check your connection and try again.',
      'error',
      'Annotations not saved',
      -1,
      {
        label: 'Retry',
        onClick: () => {
          void retryAnnotationSave().catch(() => undefined);
        },
      }
    );
  });
  registerDisposer(disposeAnnotationState);
  registerDisposer(disposeAnnotationPersistence);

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
      const annotationContext = await props.strategy.resolveAnnotationContext?.(
        rawData,
        apiResponse
      );
      const documentAnnotationContext =
        annotationContext?.documents.length === 1
          ? annotationContext.documents[0]
          : undefined;
      const savedAnnotations = documentAnnotationContext
        ? await loadSavedAnnotations(documentAnnotationContext)
        : undefined;

      const instance = await loadViewer(
        `data:application/pdf;base64,${base64Pdf}`,
        savedAnnotations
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

      await updateDocumentOutline(rawData, apiResponse);

      instance.setViewState((viewState) =>
        viewState
          .set('sidebarMode', nutrientViewer.SidebarMode.DOCUMENT_OUTLINE)
          .set('keepSelectedTool', true)
      );

      addCustomToolbarItems(rawData);

      registerEventListeners({
        onAnnotationsChanged: documentAnnotationContext
          ? scheduleAnnotationSave
          : undefined,
        onContentEditorSave: () => {
          hasContentEditorSave = true;

          // Saving a content edit resets the sidebar to the PDF's raw embedded outline; reapply ours.
          void updateDocumentOutline(rawData, apiResponse).catch((error) => {
            console.warn(
              'Failed to reapply document outline after content editing save:',
              error
            );
          });
        },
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

  const updateDocumentOutline = async (
    rawData: unknown,
    apiResponse: unknown
  ): Promise<void> => {
    await applyDocumentOutline(
      requireInstance(),
      props.strategy,
      nutrientViewer,
      rawData,
      apiResponse
    );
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
      resolveInformationContext: (data) =>
        resolveDocumentInformationContext(props.strategy, data),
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
</script>

<style scoped>
  .viewer-wrapper {
    position: relative;
  }
  .pdf-container {
    width: 100%;
    height: 90vh;
  }
  .v-skeleton-loader {
    height: 100%;
  }
</style>
