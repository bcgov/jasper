<template>
  <JudicialBinder
    v-model="selectedBinderItems"
    :courtClassCdStyle
    :binderDocuments
    :isBinderLoading
    :rolesLoading
    :roles="roles ?? []"
    :openIndividualDocument
    :removeDocumentFromBinder
    :deleteBinder="deleteCurrentBinder"
    :viewBinder="() => openMergedDocuments(binderDocuments)"
    @update:reordered="(documentData) => handleReordering(documentData)"
  />

  <v-row>
    <v-col cols="6" />
    <v-col cols="3" class="ml-auto" v-if="documentCategories.length > 1">
      <ChipMultiSelect
        v-model="selectedCategories"
        :items="documentCategories"
        :select-all-count="uniqueDocuments.length"
        placeholder="All documents"
      />
    </v-col>
  </v-row>
  <AllDocuments
    :courtClassCdStyle
    :documents="filteredDocuments"
    :rolesLoading
    :roles="roles ?? []"
    :baseHeaders="headers"
    :addDocumentToBinder
    :openIndividualDocument
    :selectedItems
    :binderDocumentIds="currentBinder?.documents.map((d) => d.documentId) ?? []"
    :hasActiveFilters="activeCategories.length > 0"
    :sectionTitle="allDocumentsSectionTitle"
    :sortBy
    :pinToBottom="isCourtSummary"
    @update:selectedItems="(val) => (selectedItems = val)"
  />

  <ActionBar
    :selected="selectedBinderItems"
    selectionPrependText="Judicial Binder document/s"
  >
    <v-btn
      size="large"
      class="mx-2"
      :prepend-icon="mdiFileDocumentMultipleOutline"
      style="letter-spacing: 0.001rem"
      @click="openMergedDocuments(selectedBinderItems)"
    >
      View together
    </v-btn>
    <v-btn
      size="large"
      class="mx-2"
      :prepend-icon="mdiNotebookRemoveOutline"
      style="letter-spacing: 0.001rem"
      @click="removeSelectedJudicialDocuments()"
    >
      Remove
    </v-btn>
  </ActionBar>
  <ActionBar
    v-if="showActionbar"
    :selected="selectedItems"
    selectionPrependText="Documents"
  >
    <template #default>
      <v-btn
        size="large"
        class="mx-2"
        :prepend-icon="mdiFileDocumentMultipleOutline"
        style="letter-spacing: 0.001rem"
        @click="openMergedDocuments(selectedItems)"
        :disabled="!enableViewTogether"
      >
        View together
      </v-btn>
      <v-btn
        size="large"
        class="mx-2"
        :prepend-icon="mdiNotebookOutline"
        style="letter-spacing: 0.001rem"
        @click="addSelectedItemsToBinder"
      >
        Add to Binder
      </v-btn>
    </template>
  </ActionBar>
</template>

<script setup lang="ts">
  import {
    getCivilDocumentType,
    prepareCivilDocumentData,
  } from '@/components/documents/DocumentUtils';
  import shared from '@/components/shared';
  import ActionBar from '@/components/shared/table/ActionBar.vue';
  import { BinderService } from '@/services';
  import { useCommonStore, useSnackbarStore } from '@/stores';
  import { Binder, BinderDocument } from '@/types';
  import { ApiResponse, getApiErrorResponse } from '@/types/ApiResponse';
  import { civilDocumentType } from '@/types/civil/jsonTypes';
  import { LookupCode } from '@/types/common';
  import {
    CourtDocumentType,
    DataTableHeader,
    DocumentData,
    DocumentRequestType,
  } from '@/types/shared';
  import { getCourtClassStyle, getRoles } from '@/utils/utils';
  import {
    getActiveSelections,
    pruneInvalidSelections,
    getSectionTitle,
    getUncategorizedCount,
    isAllOptionsSelected,
    matchesCategorySelection,
    normalizeCategory,
    OTHER_CATEGORY_LABEL,
    SCHEDULED_CATEGORY_FILTER,
    UNCATEGORIZED_CATEGORY_FILTER,
    UNCATEGORIZED_CATEGORY_LABEL,
  } from '@/utils/categoryFilterUtils';
  import {
    mdiFileDocumentMultipleOutline,
    mdiNotebookOutline,
    mdiNotebookRemoveOutline,
  } from '@mdi/js';
  import { computed, inject, onMounted, ref, watch } from 'vue';
  import ChipMultiSelect from '../common/ChipMultiSelect.vue';
  import AllDocuments from './documents/AllDocuments.vue';
  import JudicialBinder from './documents/JudicialBinder.vue';

  const props = defineProps<{
    documents: civilDocumentType[];
    courtClassCd: string;
    fileId: string;
  }>();

  const binderService = inject<BinderService>('binderService');
  const commonStore = useCommonStore();
  const snackbarStore = useSnackbarStore();

  if (!binderService) {
    throw new Error('Service is undefined.');
  }

  const SCHEDULED_CATEGORY = 'Scheduled';
  const CSR_CATEGORY = 'CSR';
  const CSR_CATEGORY_DESC = 'Court Summary';
  const AFF_FIN_STMT = 'Affidavits/Financial Stmts';
  const LITIGANT = 'Litigant';

  const selectedItems = ref<civilDocumentType[]>([]);
  const selectedBinderItems = ref<civilDocumentType[]>([]);
  const showActionbar = computed<boolean>(() => selectedItems.value.length > 1);
  const enableViewTogether = computed<boolean>(
    () => selectedItems.value.filter((d) => d.imageId).length > 1
  );
  const uniqueDocuments = computed<civilDocumentType[]>(() => {
    const seen = new Set<string>();

    return props.documents.filter((document) => {
      if (seen.has(document.civilDocumentId)) {
        return false;
      }

      seen.add(document.civilDocumentId);
      return true;
    });
  });

  const scheduledDocuments = computed(() =>
    uniqueDocuments.value.filter((doc) => doc.nextAppearanceDt)
  );
  const selectedCategories = ref<string[]>([]);
  const isBinderLoading = ref(true);
  const rolesLoading = ref(false);
  const roles = ref<LookupCode[]>();
  const currentBinder = ref<Binder>();
  let savedBinderDocuments: BinderDocument[] = [];
  const courtClassCdStyle = getCourtClassStyle(props.courtClassCd);
  const isAllSelected = computed<boolean>(() =>
    isAllOptionsSelected(
      selectedCategories.value,
      documentCategories.value.map((category) => category.value)
    )
  );
  const activeCategories = computed<string[]>(() =>
    getActiveSelections(selectedCategories.value, isAllSelected.value)
  );
  const allDocumentsSectionTitle = computed<string>(() =>
    getSectionTitle(activeCategories.value, getCategoryDisplayTitle)
  );

  const isCourtSummary = (document: civilDocumentType): boolean =>
    normalizeCategory(document.category) === normalizeCategory(CSR_CATEGORY);

  const compareDates = (dateA: string, dateB: string): number => {
    const timeA = new Date(dateA).getTime();
    const timeB = new Date(dateB).getTime();
    return (
      (Number.isNaN(timeA) ? Number.NEGATIVE_INFINITY : timeA) -
      (Number.isNaN(timeB) ? Number.NEGATIVE_INFINITY : timeB)
    );
  };

  const sortBy = computed<{ key: string; order: 'desc' | 'asc' }[]>(() => [
    { key: 'nextAppearanceDt', order: 'desc' },
    { key: 'fileSeqNo', order: 'desc' },
  ]);

  const headers = computed<DataTableHeader[]>(() => {
    const baseHeaders = shared
      .getBaseCivilDocumentTableHeaders()
      .map((header) =>
        header.key === 'nextAppearanceDt'
          ? {
              ...header,
              sortRaw: (
                documentA: civilDocumentType,
                documentB: civilDocumentType
              ) =>
                isCourtSummary(documentA) && isCourtSummary(documentB)
                  ? compareDates(documentA.filedDt, documentB.filedDt)
                  : compareDates(
                      documentA.nextAppearanceDt,
                      documentB.nextAppearanceDt
                    ),
            }
          : header
      );

    return [
      ...baseHeaders,
      {
        title: 'ACTIONS',
        key: 'binderMenu',
        align: 'end' as const,
        sortable: false,
        width: '4rem',
        maxWidth: '4rem',
      },
    ];
  });

  const labels = {
    ['physicalFileId']: props.fileId,
    ['courtClassCd']: props.courtClassCd,
    ['judgeId']: commonStore.userInfo?.userId,
  };

  const createBinderDocument = (
    document: civilDocumentType,
    order: number
  ): BinderDocument => {
    const resolvedCivilDocumentType = getCivilDocumentType(document);
    let resolvedDocumentType = DocumentRequestType.File;

    if (resolvedCivilDocumentType === CourtDocumentType.CSR) {
      resolvedDocumentType = DocumentRequestType.CourtSummary;
    } else if (resolvedCivilDocumentType === CourtDocumentType.Transcript) {
      resolvedDocumentType = DocumentRequestType.Transcript;
    }

    const binderDocument: BinderDocument = {
      documentId: document.civilDocumentId,
      category: document.category ?? '',
      imageId: document.imageId ?? '',
      fileName: document.documentTypeDescription ?? '',
      order,
      documentType: resolvedDocumentType,
      documentPageCount: null,
      fileSeqNo: document.fileSeqNo ?? '',
      swornByNm: document.swornByNm ?? '',
      filedDt: document.filedDt ?? '',
      dateGranted: (document as any).dateGranted ?? document.DateGranted ?? '',
      issues: (document.issue ?? []).map((issue) => ({
        issueNumber: issue.issueNo ?? '',
        issueDsc: issue.issueTypeDesc ?? issue.issueDsc ?? '',
      })),
      filedBy: (document.filedBy ?? []).map((filedBy) => ({
        filedByName: filedBy.filedByName ?? '',
        roleTypeCode: filedBy.roleTypeCode ?? '',
      })),
      documentSupport: (document.documentSupport ?? []).map((support) => ({
        actCd: support.actCd ?? '',
        actDsc: support.actDsc ?? '',
      })),
      orderId:
        document.category === 'Transcript' &&
        (document as any).transcriptOrderId
          ? (document as any).transcriptOrderId.toString()
          : undefined,
    };

    return binderDocument;
  };

  const getBackendCategoryDisplayTitle = (category: string): string => {
    const categoryMap: Record<string, string> = {
      affidavits: AFF_FIN_STMT,
      csr: CSR_CATEGORY_DESC,
      litigant: LITIGANT,
      other: OTHER_CATEGORY_LABEL,
    };
    return categoryMap[normalizeCategory(category)] || category.trim();
  };

  const getCategoryDisplayTitle = (category: string): string =>
    documentCategories.value.find((option) => option.value === category)
      ?.title ?? category;

  const getUncategorizedDocumentCount = (): number =>
    getUncategorizedCount(uniqueDocuments.value, (doc) => doc.category);

  const categoryCount = (category: string): number => {
    if (category === SCHEDULED_CATEGORY_FILTER) {
      return uniqueDocuments.value.filter((doc) => doc.nextAppearanceDt).length;
    }

    if (category === UNCATEGORIZED_CATEGORY_FILTER) {
      return getUncategorizedDocumentCount();
    }

    return uniqueDocuments.value.filter(
      (doc) => normalizeCategory(doc.category) === category
    ).length;
  };

  const documentCategories = computed<
    { title: string; value: string; count: number }[]
  >(() => {
    const uncategorizedDocumentCount = getUncategorizedDocumentCount();
    const categoriesByIdentity = new Map<string, string>();

    uniqueDocuments.value.forEach((document) => {
      const identity = normalizeCategory(document.category);
      if (identity && !categoriesByIdentity.has(identity)) {
        categoriesByIdentity.set(identity, document.category.trim());
      }
    });

    return (
      scheduledDocuments.value.length > 0
        ? [
            {
              title: SCHEDULED_CATEGORY,
              value: SCHEDULED_CATEGORY_FILTER,
              count: categoryCount(SCHEDULED_CATEGORY_FILTER),
            },
          ]
        : []
    ).concat(
      [...categoriesByIdentity]
        .map(([value, title]) => ({
          title: getBackendCategoryDisplayTitle(title),
          value,
          count: categoryCount(value),
        }))
        .concat(
          uncategorizedDocumentCount > 0
            ? [
                {
                  title: UNCATEGORIZED_CATEGORY_LABEL,
                  value: UNCATEGORIZED_CATEGORY_FILTER,
                  count: uncategorizedDocumentCount,
                },
              ]
            : []
        )
    );
  });

  watch(
    documentCategories,
    (categories) => {
      const filteredSelections = pruneInvalidSelections(
        selectedCategories.value,
        categories.map((category) => category.value)
      );

      if (filteredSelections.length !== selectedCategories.value.length) {
        selectedCategories.value = filteredSelections;
      }
    },
    { immediate: true }
  );

  const filterByCategory = (item: civilDocumentType) => {
    return matchesCategorySelection(
      item,
      activeCategories.value,
      (doc) => doc.category,
      {
        uncategorizedValue: UNCATEGORIZED_CATEGORY_FILTER,
        specialPredicates: {
          [SCHEDULED_CATEGORY_FILTER]: (doc) => !!doc.nextAppearanceDt,
        },
      }
    );
  };

  const filteredDocuments = computed(() =>
    uniqueDocuments.value.filter(filterByCategory)
  );

  const binderDocuments = computed(() => {
    const binderDocumentIds = currentBinder.value?.documents
      .slice()
      .sort((d) => d.order)
      .map((d) => d.documentId);

    if (!binderDocumentIds || binderDocumentIds.length === 0) {
      return [];
    }

    const documentsMaps = new Map(
      uniqueDocuments.value.map((d) => [d.civilDocumentId, d])
    );
    return binderDocumentIds
      .map((id) => documentsMaps.get(id))
      .filter((item): item is civilDocumentType => item !== undefined);
  });

  watch(
    binderDocuments,
    (documents) => {
      const binderDocumentIds = new Set(
        documents.map((document) => document.civilDocumentId)
      );

      selectedBinderItems.value = selectedBinderItems.value.filter((item) =>
        binderDocumentIds.has(item.civilDocumentId)
      );
    },
    { immediate: true }
  );
  onMounted(async () => {
    try {
      rolesLoading.value = true;
      isBinderLoading.value = true;
      const [rolesResp] = await Promise.all([getRoles(), loadBinder()]);
      roles.value = rolesResp;
    } catch (err: unknown) {
      console.error(err);
    } finally {
      rolesLoading.value = false;
      isBinderLoading.value = false;
    }
  });

  const openIndividualDocument = (data: civilDocumentType) =>
    shared.openDocumentsPdf(
      getCivilDocumentType(data),
      prepareCivilDocumentData(data)
    );

  // Binder operations are still local here until the shared binder workflow is consolidated.
  const openMergedDocuments = (items: civilDocumentType[] = []) => {
    const documents: {
      documentType: DocumentRequestType;
      documentData: DocumentData;
      groupKeyOne: string;
      groupKeyTwo: string;
      documentName: string;
      physicalFileId: string;
    }[] = [];
    items
      .filter((item) => item.imageId)
      .forEach((item) => {
        const civilDocType = getCivilDocumentType(item);
        const documentData = prepareCivilDocumentData(item);
        documents.push(
          shared.createMergedDocumentEntry(civilDocType, documentData)
        );
      });
    shared.openMergedDocuments(documents);
  };

  const loadBinder = async () => {
    let getBindersResp: ApiResponse<Binder[]> | null = null;
    try {
      // Get binders associated to the current user. In Phase 1, we are supporting 1 binder per case per user.
      getBindersResp = await binderService.getBinders(labels);
    } catch (error) {
      showBinderDenial(error);
      console.error(`Error occured while retrieving user's binders: ${error}`);
    } finally {
      currentBinder.value =
        getBindersResp &&
        getBindersResp.succeeded &&
        getBindersResp.payload.length > 0
          ? getBindersResp.payload[0]
          : ({ id: null, labels, documents: [] } as Binder);
      savedBinderDocuments = currentBinder.value.documents.map((document) => ({
        ...document,
      }));
    }
  };

  const showBinderDenial = (error: unknown) => {
    if (getApiErrorResponse(error)?.status !== 403) return false;
    snackbarStore.showSnackbar(
      'You are not authorized to access this judicial binder.',
      'error',
      'Access denied'
    );
    return true;
  };

  const addDocumentToBinder = async (document: civilDocumentType) => {
    const binderDoc = createBinderDocument(
      document,
      currentBinder.value?.documents.length ?? 0
    );

    currentBinder.value?.documents.push(binderDoc);

    await saveBinder();
  };

  const removeSelectedJudicialDocuments = async () => {
    if (!currentBinder.value?.documents) {
      return;
    }
    currentBinder.value.documents = currentBinder.value?.documents.filter(
      (d) =>
        !selectedBinderItems.value.some(
          (item) => item.civilDocumentId === d.documentId
        )
    );
    selectedBinderItems.value = [];
    await saveBinder();
  };

  const removeDocumentFromBinder = async (documentId: string) => {
    if (!currentBinder.value?.documents) {
      return;
    }
    currentBinder.value.documents = currentBinder.value?.documents.filter(
      (d) => d.documentId !== documentId
    );

    await saveBinder();
  };

  const deleteCurrentBinder = async () => {
    if (!currentBinder.value?.id) {
      return;
    }
    isBinderLoading.value = true;
    await binderService.deleteBinder(currentBinder.value.id);
    currentBinder.value = { id: null, labels, documents: [] } as Binder;
    savedBinderDocuments = [];
    isBinderLoading.value = false;
  };

  const saveBinder = async () => {
    let savedBinderResult: ApiResponse<Binder> | null = null;
    try {
      isBinderLoading.value = true;
      if (currentBinder.value?.id) {
        savedBinderResult = await binderService.updateBinder(
          currentBinder.value!
        );
      } else {
        savedBinderResult = await binderService.addBinder(currentBinder.value!);
      }
    } catch (error) {
      if (showBinderDenial(error) && currentBinder.value) {
        currentBinder.value.documents = savedBinderDocuments.map(
          (document) => ({
            ...document,
          })
        );
      }
      console.error(error);
    } finally {
      isBinderLoading.value = false;
      if (savedBinderResult && savedBinderResult.succeeded) {
        currentBinder.value = savedBinderResult.payload;
        savedBinderDocuments = currentBinder.value.documents.map(
          (document) => ({
            ...document,
          })
        );
      } else {
        console.error('Something went wrong when saving the binder.');
      }
    }
  };

  const addSelectedItemsToBinder = async () => {
    const excludedIds = new Set(
      currentBinder.value?.documents.map((d) => d.documentId)
    );

    // Exclude documents that are already in the binder
    const newDocuments = selectedItems.value.filter(
      (d) => !excludedIds.has(d.civilDocumentId)
    );

    if (newDocuments.length === 0) {
      selectedItems.value = [];
      return;
    }

    newDocuments.forEach((d) => {
      const binderDoc = createBinderDocument(
        d,
        currentBinder.value?.documents.length ?? 0
      );

      currentBinder.value?.documents.push(binderDoc);
    });

    selectedItems.value = [];
    await saveBinder();
  };

  const handleReordering = (documentData) => {
    if (!currentBinder.value?.documents) {
      return;
    }
    const docs = currentBinder.value.documents;
    const [moved] = docs.splice(documentData.oldIndex, 1);
    docs.splice(documentData.newIndex, 0, moved);
    // Update order property for each document
    docs.forEach((doc, idx) => (doc.order = idx));
    return saveBinder();
  };
</script>

<style>
  .v-chip {
    cursor: default;
  }

  .v-alert {
    font-size: 0.875rem;
  }

  .small-claims .v-alert__border {
    opacity: 100%;
    border-color: var(--bg-purple-500) !important;
  }

  .family .v-alert__border {
    opacity: 100%;
    border-color: var(--bg-green-500) !important;
  }
</style>
