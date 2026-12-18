<template>
  <Banner title="Order Details" color="#183a4a" bg-color="#62d3a4" />
  <v-container v-if="canViewDetails && state">
    <v-alert
      v-if="state.status === 'deleted'"
      type="warning"
      title="Order deleted"
      class="mb-4"
    >
      This order has been permanently deleted.
      <a href="#" class="close-tab" @click.prevent="closeTab">Close tab</a>. If
      this tab stays open, close it manually.
    </v-alert>
    <output v-if="state.status === 'loading'" class="d-block">
      Loading order details.
    </output>
    <v-alert v-else-if="state.status === 'not-found'" type="info">
      Order not found.
    </v-alert>
    <v-alert v-else-if="state.status === 'error'" type="error">
      Unable to retrieve order details.
    </v-alert>
    <dl
      v-else
      class="order-details"
      :class="{ 'text-medium-emphasis': state.status === 'deleted' }"
    >
      <div v-for="{ label, value } in fields" :key="label">
        <dt>{{ label }}</dt>
        <dd>{{ value ?? '' }}</dd>
      </div>
    </dl>

    <template v-if="canReassign">
      <v-alert
        v-if="reassignmentFeedback"
        :type="reassignmentFeedback.type"
        class="mt-4"
      >
        {{ reassignmentFeedback.message }}
        <v-btn
          v-if="refreshFailure"
          variant="text"
          :disabled="reassigning || deleting"
          @click="retryDetails"
        >
          Retry details
        </v-btn>
      </v-alert>
      <div v-if="reassignmentDetails" class="mt-4">
        <v-alert
          v-if="isEligible && judgeListStatus === 'error'"
          type="error"
          class="mb-4"
        >
          Unable to load active judges.
          <v-btn variant="text" @click="loadJudges">Retry</v-btn>
        </v-alert>
        <v-row align="start" dense>
          <v-col cols="7" sm="6" md="4" lg="3">
            <v-autocomplete
              autocomplete="off"
              v-model="selectedJudgeId"
              label="New assigned judge"
              :items="targetJudges"
              item-title="displayName"
              item-value="judgeId"
              :loading="judgeListStatus === 'loading'"
              :error-messages="reassignmentError"
              :disabled="
                !isEligible ||
                judgeListStatus !== 'loaded' ||
                reassigning ||
                deleting ||
                pendingReassignment !== null ||
                refreshFailure
              "
              class="reassignment-select"
              density="compact"
              hide-details="auto"
              clearable
            />
          </v-col>
          <v-col cols="auto">
            <v-btn
              :color="canSubmit ? 'primary' : undefined"
              :loading="reassigning"
              :disabled="!canSubmit || pendingReassignment !== null"
              @click="requestReassignment"
            >
              Reassign
            </v-btn>
          </v-col>
        </v-row>
      </div>
    </template>

    <v-alert v-if="deletionError" type="error" class="mt-4">
      {{ deletionError }}
    </v-alert>
    <v-dialog
      v-if="deletableOrder"
      :model-value="confirmingDeletion"
      max-width="480"
      aria-labelledby="delete-order-title"
      @update:model-value="updateDeletionConfirmation"
    >
      <template #activator="{ props: activatorProps }">
        <v-btn
          v-bind="activatorProps"
          color="error"
          variant="outlined"
          class="mt-4"
          :loading="deleting"
          :disabled="deleting || reassigning || pendingReassignment !== null"
        >
          Delete Order
        </v-btn>
      </template>
      <v-card>
        <v-card-title id="delete-order-title">Delete order?</v-card-title>
        <v-card-text>
          Are you sure you want to permanently delete order
          {{ deletableOrder.orderId }}? This action cannot be undone.
        </v-card-text>
        <v-card-actions>
          <v-btn @click="confirmingDeletion = false">Cancel</v-btn>
          <v-btn
            color="error"
            :disabled="deleting || reassigning"
            @click="deleteOrder"
          >
            Delete Order
          </v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
    <v-dialog
      v-if="reassignmentDetails"
      :model-value="pendingReassignment !== null"
      max-width="960"
      aria-labelledby="reassign-order-title"
      @update:model-value="updateReassignmentConfirmation"
    >
      <v-card v-if="pendingReassignment">
        <v-card-title id="reassign-order-title">
          Confirm order reassignment
        </v-card-title>
        <v-card-text>
          Are you sure you want to reassign this order to
          {{ pendingReassignment.displayName }}?
          <v-alert
            type="info"
            color="surface-light"
            border="start"
            border-color="primary"
            class="mt-4"
          >
            <template #title>
              <template v-if="pendingReassignment.daysRemaining === 0">
                This order is already eligible for automatic reassignment.
              </template>
              <template v-else>
                {{ pendingReassignment.daysRemaining }}
                {{ pendingReassignment.daysRemaining === 1 ? 'day' : 'days' }}
                remaining before automatic reassignment
              </template>
            </template>
            <template v-if="pendingReassignment.daysRemaining === 0">
              If the order remains unprocessed, it may be reassigned to the
              Regional Administrative Judge (RAJ) during the next scheduled
              automatic reassignment.
            </template>
            <template v-else>
              Manually reassigning this order will not reset the automatic
              reassignment period. If the order remains unprocessed, it may be
              automatically reassigned to the Regional Administrative Judge
              (RAJ).
            </template>
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-btn @click="pendingReassignment = null">Cancel</v-btn>
          <v-btn
            color="primary"
            :disabled="!canConfirmReassignment"
            @click="confirmReassignment"
          >
            Reassign
          </v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </v-container>
</template>

<script setup lang="ts">
  import Banner from '@/components/shared/Banner.vue';
  import { PERMISSIONS } from '@/constants/permissions';
  import type { LookupService } from '@/services/LookupService';
  import type { OrderService } from '@/services/OrderService';
  import { useCommonStore } from '@/stores';
  import { CustomAPIError } from '@/types/ApiResponse';
  import { OrderReviewStatus, type LookupCode } from '@/types/common';
  import type {
    OrderAdminDetailsResponse,
    OrderReassignmentJudge,
  } from '@/types/OrderSearch';
  import {
    formatOrderReportingDateTime,
    orderReportingLabel,
  } from '@/utils/orderReporting';
  import { isAxiosError } from 'axios';
  import { computed, inject, ref, shallowRef, watch } from 'vue';

  const props = defineProps<{ orderId: string }>();
  const injectedOrderService = inject<OrderService>('orderService');
  const lookupService = inject<LookupService>('lookupService');
  if (!injectedOrderService || !lookupService) {
    throw new Error('Order details services are not available.');
  }
  const orderService = injectedOrderService;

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
    | { status: 'loaded' | 'deleted'; details: OrderAdminDetailsResponse };
  const state = shallowRef<DetailsState | null>(null);
  const canReassign = computed(
    () =>
      canViewDetails.value &&
      state.value?.status !== 'deleted' &&
      state.value?.status !== 'not-found' &&
      commonStore.userInfo?.permissions?.includes(
        PERMISSIONS.REASSIGN_ORDERS
      ) === true
  );
  const canDelete = computed(
    () =>
      canViewDetails.value &&
      commonStore.userInfo?.permissions?.includes(PERMISSIONS.DELETE_ORDERS) ===
        true
  );
  const deletableOrder = computed(() => {
    if (!canDelete.value || state.value?.status !== 'loaded') return null;
    const { details } = state.value;
    return details.orderId.toLowerCase() === props.orderId.toLowerCase()
      ? details
      : null;
  });
  const confirmingDeletion = ref(false);
  const deleting = ref(false);
  const deletionError = ref<string | null>(null);
  let deletionScope: AbortController | undefined;
  const reassignmentDetails = computed(() => {
    if (!canReassign.value || state.value?.status !== 'loaded') return null;
    const { details } = state.value;
    return details.orderId.toLowerCase() === props.orderId.toLowerCase()
      ? details
      : null;
  });
  const reassignmentBlockers = computed(() => {
    if (!reassignmentDetails.value) return [];
    const { status, submitStatus } = reassignmentDetails.value;
    const reasons: string[] = [];
    if (status !== OrderReviewStatus.Pending && status !== 1) {
      reasons.push('Order status must be Pending.');
    }
    if (submitStatus !== 'Pending' && submitStatus !== 0) {
      reasons.push('Submit status must be Pending.');
    }
    return reasons;
  });
  const isEligible = computed(
    () =>
      reassignmentDetails.value !== null &&
      reassignmentBlockers.value.length === 0
  );
  const reassignmentError = computed(() =>
    reassignmentBlockers.value.length
      ? `Order cannot be reassigned. ${reassignmentBlockers.value.join(' ')}`
      : ''
  );
  const judges = shallowRef<OrderReassignmentJudge[]>([]);
  const judgeListStatus = ref<'idle' | 'loading' | 'loaded' | 'error'>('idle');
  const selectedJudgeId = ref<number | null>(null);
  const pendingReassignment = shallowRef<{
    orderId: string;
    judgeId: number;
    displayName: string;
    daysRemaining: number;
  } | null>(null);
  const reassigning = ref(false);
  const refreshFailure = ref(false);
  const reassignmentFeedback = shallowRef<{
    type: 'success' | 'warning' | 'error';
    message: string;
  } | null>(null);
  let reassignmentScope: AbortController | undefined;

  const targetJudges = computed(() => {
    const currentJudge =
      state.value?.status === 'loaded' ? state.value.details.judgeId : null;
    const candidates = judges.value.filter(
      ({ judgeId }) => judgeId !== currentJudge
    );
    const nameCounts = new Map<string, number>();
    for (const { displayName } of candidates) {
      nameCounts.set(displayName, (nameCounts.get(displayName) ?? 0) + 1);
    }
    return candidates.map(({ judgeId, displayName, email }) => ({
      judgeId,
      displayName:
        email && (nameCounts.get(displayName) ?? 0) > 1
          ? `${displayName} (${email})`
          : displayName,
    }));
  });
  const selectedTarget = computed(() =>
    targetJudges.value.find(({ judgeId }) => judgeId === selectedJudgeId.value)
  );
  const canSubmit = computed(
    () =>
      isEligible.value &&
      !reassigning.value &&
      !deleting.value &&
      !confirmingDeletion.value &&
      !refreshFailure.value &&
      judgeListStatus.value === 'loaded' &&
      selectedTarget.value !== undefined
  );
  const canConfirmReassignment = computed(() => {
    const pending = pendingReassignment.value;
    const target = selectedTarget.value;
    return (
      pending !== null &&
      canSubmit.value &&
      pending.orderId === props.orderId &&
      target !== undefined &&
      pending.judgeId === target.judgeId &&
      pending.displayName === target.displayName &&
      pending.daysRemaining ===
        reassignmentDetails.value?.automaticReassignmentDaysRemaining
    );
  });
  const lookups = shallowRef({
    types: [] as LookupCode[],
    priorities: [] as LookupCode[],
    statuses: [] as LookupCode[],
    submitStatuses: [] as LookupCode[],
  });

  function formatSigned(value: OrderAdminDetailsResponse['signed']) {
    if (value == null) return null;

    return value ? 'Yes' : 'No';
  }

  const fields = computed(() => {
    if (state.value?.status !== 'loaded' && state.value?.status !== 'deleted')
      return [];
    const order = state.value.details;
    const { types, priorities, statuses, submitStatuses } = lookups.value;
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
      { label: 'Signed', value: formatSigned(order.signed) },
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
        state.value = {
          status: responseStatus(error) === 404 ? 'not-found' : 'error',
        };
      }
    },
    { immediate: true, flush: 'sync' }
  );

  watch(
    [() => props.orderId, canReassign],
    ([, allowed], _, onCleanup) => {
      selectedJudgeId.value = null;
      judges.value = [];
      judgeListStatus.value = 'idle';
      reassigning.value = false;
      refreshFailure.value = false;
      reassignmentFeedback.value = null;
      reassignmentScope = undefined;
      if (!allowed) return;

      const scope = new AbortController();
      reassignmentScope = scope;
      onCleanup(() => {
        scope.abort();
        pendingReassignment.value = null;
      });
    },
    { immediate: true, flush: 'sync' }
  );

  watch(
    [() => props.orderId, canDelete],
    ([, allowed], _, onCleanup) => {
      confirmingDeletion.value = false;
      deleting.value = false;
      deletionError.value = null;
      deletionScope = undefined;
      if (!allowed) return;

      const scope = new AbortController();
      deletionScope = scope;
      onCleanup(() => scope.abort());
    },
    { immediate: true, flush: 'sync' }
  );

  watch(
    canConfirmReassignment,
    (canConfirm) => {
      if (!canConfirm) pendingReassignment.value = null;
    },
    { flush: 'sync' }
  );

  function updateDeletionConfirmation(open: boolean) {
    if (
      !open ||
      (deletableOrder.value &&
        !deleting.value &&
        !reassigning.value &&
        !pendingReassignment.value)
    ) {
      confirmingDeletion.value = open;
    }
  }

  async function deleteOrder() {
    const details = deletableOrder.value;
    const signal = deletionScope?.signal;
    if (
      !confirmingDeletion.value ||
      deleting.value ||
      reassigning.value ||
      pendingReassignment.value ||
      !details ||
      !signal ||
      signal.aborted
    )
      return;

    confirmingDeletion.value = false;
    deleting.value = true;
    deletionError.value = null;
    try {
      await orderService.deleteAdminOrder(props.orderId, signal);
      if (!signal.aborted) state.value = { status: 'deleted', details };
    } catch (error) {
      if (signal.aborted) return;
      const status = responseStatus(error);
      if (status === 404) {
        state.value = { status: 'not-found' };
      } else {
        deletionError.value =
          status === 401 || status === 403
            ? 'You are not authorized to delete this order.'
            : 'Could not confirm deletion. Check the order before trying again.';
      }
    } finally {
      if (!signal.aborted) deleting.value = false;
    }
  }

  function closeTab() {
    window.close();
  }

  async function loadJudges() {
    const signal = reassignmentScope?.signal;
    if (
      !isEligible.value ||
      !signal ||
      signal.aborted ||
      judgeListStatus.value === 'loading'
    )
      return;
    judgeListStatus.value = 'loading';
    try {
      const candidates = await orderService.getOrderReassignmentJudges(signal);
      if (signal.aborted) return;
      judges.value = candidates;
      judgeListStatus.value = 'loaded';
    } catch {
      if (!signal.aborted) judgeListStatus.value = 'error';
    }
  }

  watch(isEligible, (eligible) => {
    if (eligible && judgeListStatus.value === 'idle') void loadJudges();
  });

  function responseStatus(error: unknown) {
    return error instanceof CustomAPIError && isAxiosError(error.originalError)
      ? error.originalError.response?.status
      : undefined;
  }

  async function refreshDetails(orderId: string, signal: AbortSignal) {
    try {
      const details = await orderService.getOrderAdminDetails(orderId, signal);
      if (!signal.aborted) {
        state.value = { status: 'loaded', details };
        refreshFailure.value = false;
        reassignmentFeedback.value = {
          type: 'success',
          message: 'Order reassigned.',
        };
      }
    } catch {
      if (signal.aborted) return;
      refreshFailure.value = true;
      reassignmentFeedback.value = {
        type: 'warning',
        message: 'Order reassigned. Unable to refresh the order details.',
      };
    }
  }

  async function retryDetails() {
    const signal = reassignmentScope?.signal;
    if (
      reassigning.value ||
      deleting.value ||
      confirmingDeletion.value ||
      !refreshFailure.value ||
      !signal ||
      signal.aborted
    )
      return;
    reassigning.value = true;
    try {
      await refreshDetails(props.orderId, signal);
    } finally {
      if (!signal.aborted) reassigning.value = false;
    }
  }

  function updateReassignmentConfirmation(open: boolean) {
    if (!open) pendingReassignment.value = null;
  }

  function requestReassignment() {
    const details = reassignmentDetails.value;
    const target = selectedTarget.value;
    const signal = reassignmentScope?.signal;
    if (
      !canSubmit.value ||
      pendingReassignment.value ||
      !details ||
      !target ||
      !signal ||
      signal.aborted
    )
      return;

    const daysRemaining = details.automaticReassignmentDaysRemaining;
    if (daysRemaining != null) {
      pendingReassignment.value = {
        orderId: props.orderId,
        ...target,
        daysRemaining,
      };
      return;
    }

    void reassign(props.orderId, target.judgeId);
  }

  function confirmReassignment() {
    const pending = pendingReassignment.value;
    if (!pending || !canConfirmReassignment.value) return;

    pendingReassignment.value = null;
    void reassign(pending.orderId, pending.judgeId);
  }

  async function reassign(orderId: string, judgeId: number) {
    const signal = reassignmentScope?.signal;
    const details = reassignmentDetails.value;
    if (!canSubmit.value || !details || !signal || signal.aborted) return;

    reassigning.value = true;
    reassignmentFeedback.value = null;
    try {
      const assignment = await orderService.reassignOrder(
        orderId,
        { judgeId },
        signal
      );
      if (signal.aborted) return;

      state.value = {
        status: 'loaded',
        details: { ...details, ...assignment },
      };
      selectedJudgeId.value = null;
      reassignmentFeedback.value = {
        type: 'success',
        message: 'Order reassigned.',
      };
      await refreshDetails(orderId, signal);
    } catch (error) {
      if (signal.aborted) return;
      const status = responseStatus(error);
      if (status === 404) {
        state.value = { status: 'not-found' };
        selectedJudgeId.value = null;
      } else {
        reassignmentFeedback.value = {
          type: 'error',
          message:
            status === 503
              ? 'The active judge listing is unavailable. Try again.'
              : 'Unable to reassign the order.',
        };
      }
    } finally {
      if (!signal.aborted) reassigning.value = false;
    }
  }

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
  .reassignment-select.v-input--disabled.v-input--error
    :deep(.v-input__details) {
    opacity: 1;
    color: rgb(var(--v-theme-error));
  }

  .close-tab {
    color: inherit;
    text-decoration: underline;
  }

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
