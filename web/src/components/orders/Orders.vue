<template>
  <v-skeleton-loader
    v-if="isInitialLoading"
    :loading="isInitialLoading"
    type="table"
  ></v-skeleton-loader>
  <div class="my-4 mx-2" v-else>
    <v-expansion-panels
      class="mb-3"
      bg-color="var(--bg-gray-500)"
      :flat="true"
      multiple
      :model-value="[0]"
    >
      <v-expansion-panel>
        <v-expansion-panel-title class="px-3">
          <h5 class="m-0">
            {{ isDeskOrdersView ? 'Applications' : 'For signing' }}
            {{ pendingOrders.length > 0 ? `(${pendingOrders.length})` : '' }}
          </h5>
        </v-expansion-panel-title>
        <v-expansion-panel-text>
          <OrdersDataTable
            :data="pendingOrders"
            :viewCaseDetails="viewCaseDetails"
            :viewOrderDetails="viewOrderDetails"
            :columns="[
              'packageId',
              'priorityTypeDesc',
              'receivedDate',
              'division',
              'fileNumber',
              'styleOfCause',
              'referralNotes',
            ]"
            highlight-aged-orders
            :max-height="600"
          />
        </v-expansion-panel-text>
      </v-expansion-panel>
      <v-expansion-panel collapsed>
        <v-expansion-panel-title class="px-3">
          <h5 class="m-0">Completed</h5>
        </v-expansion-panel-title>
        <v-expansion-panel-text>
          <OrdersDataTable
            :data="completedOrders"
            :viewCaseDetails="viewCaseDetails"
            :columns="[
              'packageId',
              'priorityTypeDesc',
              'receivedDate',
              'processedDate',
              'division',
              'fileNumber',
              'styleOfCause',
              'referralNotes',
            ]"
            :sortBy="[{ key: 'processedDate', order: 'desc' }]"
            :max-height="400"
          />
        </v-expansion-panel-text>
      </v-expansion-panel>
    </v-expansion-panels>
  </div>
</template>
<script lang="ts" setup>
  import { useAutoRefresh } from '@/composables/useAutoRefresh';
  import { isDeskOrder, isPendingOrder } from '@/composables/useOrderCounts';
  import { OrderService } from '@/services';
  import {
    useCommonStore,
    useCourtFileSearchStore,
    useOrdersStore,
  } from '@/stores';
  import { Order } from '@/types';
  import { KeyValueInfo } from '@/types/common';
  import { viewOrderDetails } from '@/utils/orderDetails';
  import { getCourtClassLabel, isCourtClassLabelCriminal } from '@/utils/utils';
  import { DateTime } from 'luxon';
  import { computed, inject, onMounted } from 'vue';
  import { useRoute } from 'vue-router';

  const ordersStore = useOrdersStore();
  const courtFileSearchStore = useCourtFileSearchStore();
  const commonStore = useCommonStore();
  const orderService = inject<OrderService>('orderService');
  const route = useRoute();

  // When the route is /desk-orders show desk orders only; otherwise show non-desk orders.
  const isDeskOrdersView = computed(() => route.name === 'DeskOrders');

  const filteredOrders = computed(() =>
    (ordersStore?.orders ?? []).filter((order) =>
      isDeskOrdersView.value ? isDeskOrder(order) : !isDeskOrder(order)
    )
  );

  const isInitialLoading = computed(
    () => ordersStore.isLoading && !ordersStore.lastFetched
  );

  // Only show completed orders that were received within the last 30 days.
  const COMPLETED_ORDERS_CUTOFF_DAYS = 30;

  if (!orderService) {
    throw new Error('Service is not available!');
  }

  // Create a reactive reference to judgeId for the orders store
  const judgeId = computed(() => commonStore.userInfo?.judgeId ?? null);

  const { setupAutoRefresh } = useAutoRefresh(
    () => !!judgeId.value,
    async () => {
      await ordersStore.fetchOrders(orderService);
    },
    () => ordersStore.isLoading
  );

  onMounted(async () => {
    // Initialize orders store with reactive judgeId source
    ordersStore.initialize(orderService, judgeId);
    setupAutoRefresh();
  });

  const pendingOrders = computed(() =>
    filteredOrders.value.filter((order) => isPendingOrder(order))
  );

  const completedOrders = computed(() => {
    const cutoff = DateTime.now()
      .minus({ days: COMPLETED_ORDERS_CUTOFF_DAYS })
      .startOf('day');
    return filteredOrders.value.filter(
      (order) =>
        !isPendingOrder(order) &&
        DateTime.fromJSDate(new Date(order.receivedDate)) >= cutoff
    );
  });

  const viewCaseDetails = (item: Order) => {
    const courtClassLabel = getCourtClassLabel(item.courtClass);
    const isCriminal = isCourtClassLabelCriminal(courtClassLabel);

    const caseDetailUrl = `/${isCriminal ? 'criminal-file' : 'civil-file'}/${item.physicalFileId}`;

    const files: KeyValueInfo[] = [
      {
        key: item.physicalFileId,
        value: item.courtFileNumber,
      },
    ];
    courtFileSearchStore.addFilesForViewing({
      searchCriteria: {},
      searchResults: [],
      files,
    });

    window.open(caseDetailUrl, '_blank');
  };
</script>
<style scoped>
  :deep(.v-expansion-panel) {
    margin-top: 0;
    margin-bottom: 1rem;
  }

  :deep(.v-expansion-panel-title) {
    min-height: 48px !important;
  }

  .v-expansion-panel-text {
    background-color: var(--bg-white-500) !important;
  }

  :deep(.v-expansion-panel-text__wrapper) {
    padding: 0 !important;
  }
</style>
