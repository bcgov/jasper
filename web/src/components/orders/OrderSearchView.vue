<template>
  <Banner title="Search Orders" color="#183a4a" bg-color="#62d3a4" />
  <v-container v-if="canSearch">
    <v-form @submit.prevent="handleSearch">
      <v-row dense>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-text-field
            v-model="draft.orderId"
            label="ID"
            autocomplete="off"
            density="compact"
            clearable
            hide-details="auto"
            :error-messages="validation.orderId"
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-text-field
            :key="nativeInputVersion"
            id="order-search-package"
            v-model="draft.packageNumber"
            label="Package #"
            type="number"
            step="1"
            density="compact"
            clearable
            hide-details="auto"
            :error-messages="validation.packageNumber"
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="3">
          <v-autocomplete
            v-model="draft.judgeId"
            label="Judge Assigned To"
            autocomplete="off"
            :items="judgeOptions"
            :loading="isLoadingJudges"
            :disabled="isLoadingJudges || judgeOptionsFailed"
            density="compact"
            clearable
            hide-details="auto"
          >
            <template #item="{ props, item }">
              <v-list-item
                v-bind="props"
                :subtitle="
                  duplicateJudgeNames.has(item.title)
                    ? String(item.value)
                    : undefined
                "
              />
            </template>
          </v-autocomplete>
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-select
            v-model="draft.orderTypeCode"
            label="Type"
            :items="lookups.types.items"
            item-title="shortDesc"
            item-value="code"
            :loading="lookups.types.status === 'loading'"
            :disabled="lookups.types.status !== 'loaded'"
            density="compact"
            hide-details
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-select
            v-model="draft.priorityCode"
            label="Priority"
            :items="lookups.priorities.items"
            item-title="shortDesc"
            item-value="code"
            :loading="lookups.priorities.status === 'loading'"
            :disabled="lookups.priorities.status !== 'loaded'"
            density="compact"
            hide-details
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-text-field
            :key="nativeInputVersion"
            id="order-search-from"
            v-model="draft.receivedFrom"
            label="Received From"
            hint="To search a single day, enter a date here and leave Received To blank."
            type="date"
            persistent-hint
            clearable
            density="compact"
            :error-messages="validation.receivedFrom"
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-text-field
            :key="nativeInputVersion"
            id="order-search-to"
            v-model="draft.receivedTo"
            label="Received To"
            type="date"
            clearable
            density="compact"
            hide-details="auto"
            :error-messages="validation.receivedTo"
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="3">
          <v-select
            v-model="draft.status"
            label="Status"
            :items="lookups.statuses.items"
            item-title="shortDesc"
            item-value="code"
            :loading="lookups.statuses.status === 'loading'"
            :disabled="lookups.statuses.status !== 'loaded'"
            density="compact"
            hide-details
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-select
            v-model="draft.submitStatus"
            label="Submit Status"
            :items="lookups.submitStatuses.items"
            item-title="shortDesc"
            item-value="code"
            :loading="lookups.submitStatuses.status === 'loading'"
            :disabled="lookups.submitStatuses.status !== 'loaded'"
            density="compact"
            hide-details
          />
        </v-col>
        <v-col cols="12" sm="6" md="4" lg="2">
          <v-select
            v-model="draft.signed"
            label="Signed"
            :items="signedOptions"
            density="compact"
            hide-details
          />
        </v-col>
      </v-row>
      <v-alert
        v-if="judgeOptionsFailed"
        type="warning"
        class="mt-2"
        role="alert"
      >
        Assigned judge options could not be loaded. You can still search using
        the other filters.
      </v-alert>
      <v-alert v-if="lookupFailed" type="warning" class="mt-2" role="alert">
        Some order filter options could not be loaded. You can still search
        using the available filters.
      </v-alert>
      <div class="mt-2">
        <ActionButtons size="large" @reset="resetForm" />
      </div>
    </v-form>

    <v-alert v-if="searchFailed" type="error" class="mt-4" role="alert">
      Orders could not be loaded. Try searching again.
    </v-alert>
    <section
      v-else-if="appliedCriteria"
      aria-label="Order search results"
      class="mt-4"
    >
      <div
        v-if="results"
        class="d-flex flex-wrap align-center justify-space-between mb-2"
      >
        <output>{{ results.totalCount }} matching orders</output>
        <v-btn-secondary
          v-if="canExport"
          text="Export to CSV"
          :loading="isExporting"
          :disabled="isExporting"
          @click="exportCsv"
        />
      </div>
      <v-defaults-provider :defaults="{ VSelect: { clearable: false } }">
        <v-data-table-server
          :headers="headers"
          :items="isSearching ? [] : (results?.records ?? [])"
          :items-length="results?.totalCount ?? 0"
          :page="pageOptions.page"
          :items-per-page="pageOptions.pageSize"
          :sort-by="tableSort"
          :items-per-page-options="[25, 50, 100]"
          :hide-default-footer="!results?.totalCount"
          :show-select="false"
          :loading="isSearching"
          :aria-busy="isSearching"
          item-value="orderId"
          loading-text="Searching orders…"
          no-data-text="No matching orders."
          density="compact"
          must-sort
          @update:options="changeTableOptions"
        >
          <template #[`item.orderId`]="{ item }">
            <RouterLink
              v-if="canViewOrderDetails"
              :to="{
                name: 'OrderAdminDetails',
                params: { orderId: item.orderId },
              }"
              class="order-search-wrap"
              target="_blank"
              rel="noopener"
            >
              {{ item.orderId }}
            </RouterLink>
            <span v-else class="order-search-wrap">{{ item.orderId }}</span>
          </template>
          <template #[`item.judgeName`]="{ item }">
            <span class="order-search-wrap">{{ item.judgeName }}</span>
          </template>
          <template #[`item.orderTypeCode`]="{ item }">
            {{ displayLabel(lookups.types.items, item.orderTypeCode) }}
          </template>
          <template #[`item.priorityCode`]="{ item }">
            {{ displayLabel(lookups.priorities.items, item.priorityCode) }}
          </template>
          <template #[`item.status`]="{ item }">
            {{ displayLabel(lookups.statuses.items, item.status) }}
          </template>
          <template #[`item.submitStatus`]="{ item }">
            {{ displayLabel(lookups.submitStatuses.items, item.submitStatus) }}
          </template>
          <template #[`item.signed`]="{ item }">
            <input
              v-if="item.signed != null"
              type="checkbox"
              :checked="item.signed"
              aria-label="Signed"
              disabled
            />
          </template>
          <template #[`item.receivedUtc`]="{ item }">
            {{ formatReceived(item.receivedUtc) }}
          </template>
        </v-data-table-server>
      </v-defaults-provider>
    </section>
  </v-container>
</template>

<script setup lang="ts">
  import Banner from '@/components/shared/Banner.vue';
  import ActionButtons from '@/components/shared/Form/ActionButtons.vue';
  import { PERMISSIONS } from '@/constants/permissions';
  import type { LookupService } from '@/services/LookupService';
  import type { OrderService } from '@/services/OrderService';
  import { useCommonStore } from '@/stores';
  import { useSnackbarStore } from '@/stores/SnackbarStore';
  import type { LookupCode } from '@/types/common';
  import type {
    OrderSearchCriteria,
    OrderSearchPageOptions,
    OrderSearchResponse,
    OrderSearchSortField,
  } from '@/types/OrderSearch';
  import {
    formatOrderReportingDateTime as formatReceived,
    orderReportingLabel as displayLabel,
  } from '@/utils/orderReporting';
  import { DateTime } from 'luxon';
  import {
    computed,
    inject,
    onBeforeUnmount,
    reactive,
    ref,
    shallowRef,
    watch,
  } from 'vue';

  type SearchDraft = Omit<OrderSearchCriteria, 'packageNumber'> & {
    packageNumber?: string | null;
  };
  type ValidationErrors = Partial<
    Record<'orderId' | 'packageNumber' | 'receivedFrom' | 'receivedTo', string>
  >;

  type OrderLookup = {
    items: LookupCode[];
    status: 'idle' | 'loading' | 'loaded' | 'failed';
  };
  const emptyLookup = (): OrderLookup => ({ items: [], status: 'idle' });
  const lookups = reactive({
    types: emptyLookup(),
    priorities: emptyLookup(),
    statuses: emptyLookup(),
    submitStatuses: emptyLookup(),
  });
  const lookupFailed = computed(() =>
    Object.values(lookups).some((lookup) => lookup.status === 'failed')
  );
  let lookupRequest: AbortController | undefined;
  const signedOptions = [
    { title: 'Yes', value: true },
    { title: 'No', value: false },
  ];

  const headers = [
    { title: 'ID', key: 'orderId' },
    { title: 'Package #', key: 'packageNumber' },
    { title: 'Judge Assigned To', key: 'judgeName', sortable: false },
    { title: 'Type', key: 'orderTypeCode' },
    { title: 'Priority', key: 'priorityCode' },
    { title: 'Status', key: 'status' },
    { title: 'Submit Status', key: 'submitStatus' },
    { title: 'Signed', key: 'signed' },
    { title: 'Received Date/Time', key: 'receivedUtc' },
  ];
  const sortKeys: Record<OrderSearchSortField, string> = {
    OrderId: 'orderId',
    PackageNumber: 'packageNumber',
    Status: 'status',
    SubmitStatus: 'submitStatus',
    Signed: 'signed',
    Received: 'receivedUtc',
    OrderType: 'orderTypeCode',
    Priority: 'priorityCode',
  };
  const defaultPageOptions: OrderSearchPageOptions = {
    page: 1,
    pageSize: 50,
    sortField: 'Received',
    descending: true,
  };
  const pageOptions = ref({ ...defaultPageOptions });
  const tableSort = computed<{ key: string; order: 'asc' | 'desc' }[]>(() => [
    {
      key: sortKeys[pageOptions.value.sortField],
      order: pageOptions.value.descending ? 'desc' : 'asc',
    },
  ]);

  const injectedOrderService = inject<OrderService>('orderService');
  if (!injectedOrderService) {
    throw new Error('Order service is not available.');
  }
  const orderService = injectedOrderService;
  const injectedLookupService = inject<LookupService>('lookupService');
  if (!injectedLookupService) {
    throw new Error('Lookup service is not available.');
  }
  const lookupService = injectedLookupService;
  const commonStore = useCommonStore();
  const snackbarStore = useSnackbarStore();
  const permissions = computed(() => commonStore.userInfo?.permissions ?? []);
  const canViewOrderDetails = computed(() =>
    permissions.value.includes(PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS)
  );
  const canSearch = computed(() =>
    permissions.value.includes(PERMISSIONS.SEARCH_ORDERS)
  );
  const hasExportPermission = computed(
    () =>
      canSearch.value && permissions.value.includes(PERMISSIONS.EXPORT_ORDERS)
  );

  const draft = ref<SearchDraft>({});
  const nativeInputVersion = ref(0);
  const validation = ref<ValidationErrors>({});
  const appliedCriteria = shallowRef<OrderSearchCriteria>();
  const results = shallowRef<OrderSearchResponse>();
  const isSearching = ref(false);
  const searchFailed = ref(false);
  let searchRequest: AbortController | undefined;

  const judgeOptions = ref<{ title: string; value: number }[]>([]);
  const duplicateJudgeNames = computed(() => {
    const seen = new Set<string>();
    const duplicates = new Set<string>();
    for (const { title } of judgeOptions.value) {
      if (seen.has(title)) duplicates.add(title);
      seen.add(title);
    }
    return duplicates;
  });
  const isLoadingJudges = ref(false);
  const judgeOptionsFailed = ref(false);
  let judgeRequest: AbortController | undefined;

  const canExport = computed(
    () => hasExportPermission.value && (results.value?.totalCount ?? 0) > 0
  );
  const isExporting = ref(false);
  let exportRequest: AbortController | undefined;

  function validDate(value: string) {
    return (
      /^\d{4}-\d{2}-\d{2}$/.test(value) &&
      value >= '0001-01-01' &&
      DateTime.fromISO(value, { zone: 'UTC' }).isValid
    );
  }

  function handleSearch(event: Event) {
    if (!canSearch.value) return;

    const { criteria, errors } = readSearchDraft(
      event.target as HTMLFormElement,
      draft.value
    );
    validation.value = errors;
    if (Object.keys(errors).length) return;

    cancelExport();
    results.value = undefined;
    appliedCriteria.value = criteria;
    pageOptions.value = { ...pageOptions.value, page: 1 };
    void loadPage();
  }

  function readSearchDraft(form: HTMLFormElement, searchDraft: SearchDraft) {
    const { orderId, packageNumber, receivedFrom, receivedTo, ...selected } =
      searchDraft;
    const id = orderId?.trim() || undefined;
    const packageText = packageNumber?.trim() ?? '';
    const packageValue = packageText ? Number(packageText) : undefined;
    const errors = validateReceivedDates(form, receivedFrom, receivedTo);

    if (id && !/^[0-9a-f]{24}$/i.test(id)) {
      errors.orderId = 'Enter a 24-character hexadecimal order ID.';
    }
    if (
      hasBadInput(form, 'order-search-package') ||
      (packageValue !== undefined &&
        (!/^[+-]?\d+$/.test(packageText) ||
          packageValue < -2147483648 ||
          packageValue > 2147483647))
    ) {
      errors.packageNumber =
        'Enter a whole number from −2,147,483,648 to 2,147,483,647.';
    }

    const criteria: OrderSearchCriteria = {
      ...selected,
      orderId: id,
      packageNumber: packageValue,
      receivedFrom: receivedFrom || undefined,
      receivedTo: receivedTo || undefined,
    };
    return { criteria, errors };
  }

  function hasBadInput(form: HTMLFormElement, id: string) {
    return form.querySelector<HTMLInputElement>(`#${id}`)?.validity.badInput;
  }

  function validateReceivedDates(
    form: HTMLFormElement,
    receivedFrom?: string | null,
    receivedTo?: string | null
  ): ValidationErrors {
    const errors: ValidationErrors = {};
    if (
      hasBadInput(form, 'order-search-from') ||
      (receivedFrom && !validDate(receivedFrom))
    ) {
      errors.receivedFrom = 'Enter a valid Received From date.';
    }
    if (
      hasBadInput(form, 'order-search-to') ||
      (receivedTo && !validDate(receivedTo))
    ) {
      errors.receivedTo = 'Enter a valid Received To date.';
    }
    if (errors.receivedFrom || errors.receivedTo) return errors;

    if (receivedFrom && receivedTo && receivedTo < receivedFrom) {
      return { receivedTo: 'Received To must be on or after Received From.' };
    }
    if ((receivedTo || receivedFrom) !== '9999-12-31') return errors;

    const lastDateField = receivedTo ? 'receivedTo' : 'receivedFrom';
    return { [lastDateField]: 'Enter a date before 31-Dec-9999.' };
  }

  async function loadPage() {
    const criteria = appliedCriteria.value;
    if (!canSearch.value || !criteria) return;

    const options = pageOptions.value;
    searchRequest?.abort();
    const request = new AbortController();
    searchRequest = request;
    isSearching.value = true;
    searchFailed.value = false;

    try {
      const response = await orderService.searchOrders(
        criteria,
        options,
        request.signal
      );
      if (searchRequest !== request) return;

      const lastPage = Math.max(
        1,
        Math.ceil(response.totalCount / options.pageSize)
      );
      if (options.page > lastPage) {
        pageOptions.value = { ...options, page: lastPage };
        // Matching records can move to an earlier page between requests.
        if (response.totalCount > 0) {
          void loadPage();
          return;
        }
      }
      results.value = response;
    } catch {
      if (searchRequest !== request) return;
      results.value = undefined;
      searchFailed.value = true;
      cancelExport();
    } finally {
      if (searchRequest === request) {
        searchRequest = undefined;
        isSearching.value = false;
      }
    }
  }

  function changeTableOptions(options: {
    page: number;
    itemsPerPage: number;
    sortBy: readonly { key: string; order?: boolean | 'asc' | 'desc' }[];
  }) {
    if (!appliedCriteria.value) return;

    const [sort] = options.sortBy;
    const requestedSort = (
      Object.keys(sortKeys) as OrderSearchSortField[]
    ).find((field) => sortKeys[field] === sort?.key);
    const current = pageOptions.value;
    const sortField = requestedSort ?? defaultPageOptions.sortField;
    const descending = requestedSort
      ? sort.order === 'desc'
      : defaultPageOptions.descending;
    const pageSize = options.itemsPerPage;
    const changed =
      pageSize !== current.pageSize ||
      sortField !== current.sortField ||
      descending !== current.descending;
    const page = changed ? 1 : options.page;
    if (!changed && page === current.page) {
      // Vuetify's mobile sort selector can clear its value even with must-sort.
      if (!requestedSort) pageOptions.value = { ...current };
      return;
    }

    pageOptions.value = { page, pageSize, sortField, descending };
    void loadPage();
  }

  function reset() {
    searchRequest?.abort();
    searchRequest = undefined;
    cancelExport();
    draft.value = {};
    validation.value = {};
    appliedCriteria.value = undefined;
    results.value = undefined;
    pageOptions.value = { ...defaultPageOptions };
    isSearching.value = false;
    searchFailed.value = false;
  }

  function resetForm() {
    reset();
    // Native date and number fields can hold partial input with an empty model.
    nativeInputVersion.value++;
  }

  // Load judges that belong to at least one order, instead of just the list of judges in JASPER.
  async function loadOrderJudges() {
    const request = new AbortController();
    judgeRequest = request;
    isLoadingJudges.value = true;
    judgeOptionsFailed.value = false;
    try {
      const { assignedJudges } = await orderService.getOrderSearchJudges(
        request.signal
      );
      if (judgeRequest !== request) return;
      judgeOptions.value = assignedJudges.map(({ judgeId, displayName }) => ({
        title: displayName?.trim() || String(judgeId),
        value: judgeId,
      }));
    } catch {
      if (judgeRequest === request) judgeOptionsFailed.value = true;
    } finally {
      if (judgeRequest === request) {
        judgeRequest = undefined;
        isLoadingJudges.value = false;
      }
    }
  }

  async function loadOrderLookups() {
    const request = new AbortController();
    lookupRequest = request;

    async function load(
      lookup: OrderLookup,
      fetchCodes: () => Promise<LookupCode[]>
    ) {
      lookup.status = 'loading';
      try {
        const items = await fetchCodes();
        if (lookupRequest !== request) return;
        if (!Array.isArray(items)) {
          throw new TypeError('Unexpected order lookup response.');
        }
        lookup.items = items;
        lookup.status = 'loaded';
      } catch {
        if (lookupRequest === request) lookup.status = 'failed';
      }
    }

    await Promise.all([
      load(lookups.types, () => lookupService.getOrderTypes(request.signal)),
      load(lookups.priorities, () =>
        lookupService.getOrderPriorities(request.signal)
      ),
      load(lookups.statuses, () =>
        lookupService.getOrderStatuses(request.signal)
      ),
      load(lookups.submitStatuses, () =>
        lookupService.getOrderSubmitStatuses(request.signal)
      ),
    ]);
    if (lookupRequest === request) lookupRequest = undefined;
  }

  function cancelExport() {
    exportRequest?.abort();
    exportRequest = undefined;
    isExporting.value = false;
  }

  async function exportCsv() {
    const criteria = appliedCriteria.value;
    if (!criteria || !canExport.value || isExporting.value) return;

    const request = new AbortController();
    exportRequest = request;
    isExporting.value = true;
    try {
      const csv = await orderService.exportOrders(criteria, request.signal);
      if (exportRequest !== request) return;
      if (!csv || !/^text\/csv(?:;|$)/i.test(csv.type)) {
        throw new Error('Unexpected order export response.');
      }

      const link = document.createElement('a');
      const url = URL.createObjectURL(csv);
      try {
        link.href = url;
        const exportDate = DateTime.now()
          .setZone('UTC-7')
          .toFormat('dd-MM-yyyy', { locale: 'en-CA' });
        link.download = `jasper_eorders_export-${exportDate}.csv`;
        document.body.appendChild(link);
        link.click();
      } finally {
        link.remove();
        // Give the browser a chance to start consuming the download URL.
        setTimeout(() => URL.revokeObjectURL(url), 0);
      }
    } catch {
      if (exportRequest === request) {
        snackbarStore.showSnackbar(
          'Orders could not be exported. Try again.',
          '#b84157',
          'Error'
        );
      }
    } finally {
      if (exportRequest === request) {
        exportRequest = undefined;
        isExporting.value = false;
      }
    }
  }

  watch(
    canSearch,
    (allowed) => {
      if (allowed) {
        void loadOrderJudges();
        void loadOrderLookups();
      } else {
        reset();
        lookupRequest?.abort();
        lookupRequest = undefined;
        for (const lookup of Object.values(lookups)) {
          Object.assign(lookup, emptyLookup());
        }
        judgeRequest?.abort();
        judgeRequest = undefined;
        judgeOptions.value = [];
        isLoadingJudges.value = false;
      }
    },
    { immediate: true, flush: 'sync' }
  );
  watch(
    hasExportPermission,
    (allowed) => {
      if (!allowed) cancelExport();
    },
    { flush: 'sync' }
  );

  onBeforeUnmount(() => {
    searchRequest?.abort();
    searchRequest = undefined;
    judgeRequest?.abort();
    judgeRequest = undefined;
    lookupRequest?.abort();
    lookupRequest = undefined;
    cancelExport();
  });
</script>

<style scoped>
  .order-search-wrap {
    overflow-wrap: anywhere;
  }
</style>
