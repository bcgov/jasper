<template>
  <Banner title="Order Details" color="#183a4a" bg-color="#62d3a4" />
  <v-container v-if="canViewDetails && state">
    <p v-if="state.status === 'loading'" role="status">
      Loading order details.
    </p>
    <v-alert v-else-if="state.status === 'not-found'" type="info">
      Order not found.
    </v-alert>
    <v-alert v-else-if="state.status === 'error'" type="error">
      Unable to retrieve order details.
    </v-alert>
    <dl v-else class="order-details">
      <div v-for="{ label, value } in fields" :key="label">
        <dt>{{ label }}</dt>
        <dd>{{ value ?? '' }}</dd>
      </div>
    </dl>
  </v-container>
</template>

<script setup lang="ts">
  import Banner from '@/components/shared/Banner.vue';
  import { PERMISSIONS } from '@/constants/permissions';
  import type { LookupService } from '@/services/LookupService';
  import type { OrderService } from '@/services/OrderService';
  import { useCommonStore } from '@/stores';
  import { CustomAPIError } from '@/types/ApiResponse';
  import type { LookupCode } from '@/types/common';
  import type { OrderAdminDetailsResponse } from '@/types/OrderSearch';
  import {
    formatOrderReportingDateTime,
    orderReportingLabel,
  } from '@/utils/orderReporting';
  import { isAxiosError } from 'axios';
  import { computed, inject, shallowRef, watch } from 'vue';

  const props = defineProps<{ orderId: string }>();
  const orderService = inject<OrderService>('orderService');
  const lookupService = inject<LookupService>('lookupService');
  if (!orderService || !lookupService) {
    throw new Error('Order details services are not available.');
  }

  const commonStore = useCommonStore();
  const canViewDetails = computed(() => {
    const user = commonStore.userInfo;
    return (
      user?.isActive === true &&
      !!user.roles?.length &&
      !!user.judgeId &&
      user.permissions?.includes(PERMISSIONS.VIEW_ORDER_ADMIN_DETAILS) === true
    );
  });

  type DetailsState =
    | { status: 'loading' | 'not-found' | 'error' }
    | { status: 'loaded'; details: OrderAdminDetailsResponse };
  const state = shallowRef<DetailsState | null>(null);
  const lookups = shallowRef({
    types: [] as LookupCode[],
    priorities: [] as LookupCode[],
    statuses: [] as LookupCode[],
    submitStatuses: [] as LookupCode[],
  });

  const fields = computed(() => {
    if (state.value?.status !== 'loaded') return [];
    const order = state.value.details;
    const { types, priorities, statuses, submitStatuses } = lookups.value;
    const signed = order.signed == null ? null : order.signed ? 'Yes' : 'No';
    return [
      { label: 'ID', value: order.orderId },
      { label: 'Package ID', value: order.packageNumber },
      { label: 'Type', value: orderReportingLabel(types, order.orderTypeCode) },
      {
        label: 'Priority',
        value: orderReportingLabel(priorities, order.priorityCode),
      },
      { label: 'Status', value: orderReportingLabel(statuses, order.status) },
      {
        label: 'Submit Status',
        value: orderReportingLabel(submitStatuses, order.submitStatus),
      },
      { label: 'Signed', value: signed },
      {
        label: 'Received Date/Time',
        value: formatOrderReportingDateTime(order.receivedUtc),
      },
      {
        label: 'Updated Date/Time',
        value: formatOrderReportingDateTime(order.updatedUtc),
      },
      {
        label: 'Processed Date/Time',
        value: formatOrderReportingDateTime(order.processedUtc),
      },
      { label: 'Assigned To', value: order.judgeName },
      { label: 'File Number', value: order.fileNumber },
      { label: 'Style of Cause', value: order.styleOfCause },
      { label: 'Location', value: order.location },
    ];
  });

  watch(
    [() => props.orderId, canViewDetails],
    async ([orderId, canView], _, onCleanup) => {
      if (!canView) {
        state.value = null;
        return;
      }

      const request = new AbortController();
      onCleanup(() => request.abort());
      state.value = { status: 'loading' };

      try {
        const details = await orderService.getOrderAdminDetails(
          orderId,
          request.signal
        );
        if (!request.signal.aborted) {
          state.value = { status: 'loaded', details };
        }
      } catch (error) {
        if (request.signal.aborted) return;
        const response =
          error instanceof CustomAPIError && isAxiosError(error.originalError)
            ? error.originalError.response
            : undefined;
        state.value = {
          status: response?.status === 404 ? 'not-found' : 'error',
        };
      }
    },
    { immediate: true, flush: 'sync' }
  );

  watch(
    canViewDetails,
    async (canView, _, onCleanup) => {
      if (!canView) return;

      const request = new AbortController();
      onCleanup(() => request.abort());
      const { signal } = request;
      const [types, priorities, statuses, submitStatuses] = await Promise.all(
        [
          lookupService.getOrderTypes(signal),
          lookupService.getOrderPriorities(signal),
          lookupService.getOrderStatuses(signal),
          lookupService.getOrderSubmitStatuses(signal),
        ].map((lookup) => lookup.catch(() => []))
      );
      if (!signal.aborted) {
        lookups.value = { types, priorities, statuses, submitStatuses };
      }
    },
    { immediate: true }
  );
</script>

<style scoped>
  .order-details > div {
    display: grid;
    grid-template-columns: min(45%, 12rem) minmax(0, 1fr);
    gap: 0.75rem;
    padding-block: 0.25rem;
  }

  .order-details dt {
    font-weight: 600;
  }

  .order-details dd {
    margin: 0;
    overflow-wrap: anywhere;
  }
</style>
