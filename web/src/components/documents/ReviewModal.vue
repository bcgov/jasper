<template>
  <v-dialog v-model="show" persistent max-width="750">
    <v-card>
      <!-- Header -->
      <v-card-title class="d-flex align-center">
        <v-icon class="me-2" :icon="mdiPencilBoxOutline" />
        {{ title }}
        <v-spacer />
        <v-btn
          icon
          variant="text"
          density="comfortable"
          :disabled="submitting"
          @click="show = false"
          aria-label="Close dialog"
        >
          <v-icon :icon="mdiClose" />
        </v-btn>
      </v-card-title>
      <v-divider class="my-0" />

      <!-- Submitted confirmation -->
      <template v-if="submitted">
        <v-card-text class="text-center py-8">
          <v-icon
            size="56"
            color="success"
            :icon="mdiCheckCircleOutline"
            class="mb-4"
          />
          <p>Your review has been submitted.</p>
          <p>
            Return to the <strong>Orders dashboard</strong> tab to continue
            processing.
          </p>

          <v-alert
            v-if="autoCloseSeconds > 0"
            type="info"
            variant="tonal"
            density="comfortable"
            class="mt-6 d-inline-flex"
          >
            This tab will close in {{ autoCloseSeconds }} second{{
              autoCloseSeconds === 1 ? '' : 's'
            }}.
          </v-alert>

          <v-alert
            v-if="closeBlocked"
            type="warning"
            variant="tonal"
            density="comfortable"
            class="mt-6 d-inline-flex text-start"
          >
            This tab couldn't be closed automatically. Please close it manually
            to return to the Orders dashboard.
          </v-alert>
        </v-card-text>
      </template>

      <!-- Review form -->
      <template v-else>
        <!-- Body -->
        <v-card-text class="py-0">
          <!-- Comments Section -->
          <div>
            <p class="text-body-2 text-medium-emphasis mb-3">
              Add any notes or reasoning for your decision. These comments will
              be saved with the order. <br />
              <span v-if="!isCurrentDeskOrder"
                ><strong>Required</strong> for any action other than
                Submit.</span
              >
            </p>

            <v-textarea
              ref="commentsRef"
              v-model="comments"
              label="Comments for Registry"
              rows="4"
              auto-grow
              clearable
              variant="outlined"
              :hide-details="true"
            />
          </div>

          <DocumentUpload
            class="mt-3"
            v-if="isFamilyDeskOrder && !props.canApprove"
            :disabled="!isFamilyDeskOrder"
            v-model:show="show"
            v-model:selectedFile="selectedUpload"
            text="Attach Desk Order"
            :supportedTypes="isFamilyDeskOrder ? '.docx' : ''"
            :collapsible="false"
          />
        </v-card-text>

        <v-card-text class="pb-0">
          <v-alert
            v-if="!canApprove"
            type="warning"
            variant="tonal"
            density="comfortable"
          >
            {{
              isFamilyDeskOrder
                ? 'Document upload is required before submitting the order.'
                : 'Document signature is required before submitting.'
            }}
          </v-alert>
          <v-alert
            v-if="submitError"
            type="error"
            variant="tonal"
            density="comfortable"
            :class="{ 'mt-3': !canApprove }"
            data-testid="review-submit-error"
          >
            {{ submitError }}
          </v-alert>
        </v-card-text>
        <!-- Actions -->
        <v-card-actions class="px-6 py-4">
          <v-btn
            v-if="!isCurrentDeskOrder"
            color="error"
            variant="text"
            :prepend-icon="mdiClose"
            :disabled="!canReject || submitting"
            :loading="
              submitting && pendingStatus === OrderReviewStatus.Unapproved
            "
            @click="submitReview(OrderReviewStatus.Unapproved)"
          >
            Reject
          </v-btn>
          <v-spacer />
          <v-btn
            color="success"
            size="large"
            :prepend-icon="mdiCheckBold"
            :disabled="!canApprove || submitting"
            :loading="
              submitting &&
              pendingStatus !== null &&
              [
                OrderReviewStatus.Approved,
                OrderReviewStatus.OrderMade,
              ].includes(pendingStatus)
            "
            @click="
              submitReview(
                isCurrentDeskOrder
                  ? OrderReviewStatus.OrderMade
                  : OrderReviewStatus.Approved
              )
            "
          >
            Submit
          </v-btn>
        </v-card-actions>
      </template>
    </v-card>
  </v-dialog>
</template>

<script setup lang="ts">
  import { isDeskOrder } from '@/composables/useOrderCounts.js';
  import { useOrdersStore } from '@/stores';
  import { OrderReview } from '@/types';
  import { OrderCourtLisTypeEnum, OrderReviewStatus } from '@/types/common';
  import { arrayBufferToBase64 } from '@/utils/utils';
  import {
    mdiCheckBold,
    mdiCheckCircleOutline,
    mdiClose,
    mdiPencilBoxOutline,
  } from '@mdi/js';
  import { computed, onBeforeUnmount, ref, watch } from 'vue';
  import { useRoute } from 'vue-router';
  import DocumentUpload from './DocumentUpload.vue';

  const AUTO_CLOSE_SECONDS = 15;

  const props = defineProps<{
    canApprove: boolean;
    reviewOrder: (review: OrderReview) => Promise<void>;
  }>();

  const show = defineModel<boolean>({ type: Boolean, required: true });

  const comments = ref<string>('');
  const selectedUpload = ref<File | null>(null);
  const submitted = ref<boolean>(false);
  const submitting = ref<boolean>(false);
  const submitError = ref<string>('');
  const pendingStatus = ref<OrderReviewStatus | null>(null);
  const autoCloseSeconds = ref<number>(0);
  const closeBlocked = ref<boolean>(false);
  let autoCloseTimer: ReturnType<typeof setInterval> | null = null;
  const canReject = computed<boolean>(() => comments.value?.length > 0);
  const canApprove = computed<boolean>(
    () => props.canApprove || selectedUpload.value !== null
  );
  const orderStore = useOrdersStore();
  const route = useRoute();
  const orderId = computed(() => (route.query.id as string) ?? null);
  const currentOrder = computed(() =>
    orderId.value
      ? orderStore.orders.find((o) => o.id === orderId.value)
      : undefined
  );

  const isFamilyDeskOrder = computed(
    () => currentOrder.value?.courtListType === OrderCourtLisTypeEnum.PFM
  );

  const isCurrentDeskOrder = computed(
    () => !!currentOrder.value && isDeskOrder(currentOrder.value)
  );

  watch(show, (newVal) => {
    if (!newVal) {
      selectedUpload.value = null;
      comments.value = '';
      submitted.value = false;
      submitting.value = false;
      submitError.value = '';
      pendingStatus.value = null;
      closeBlocked.value = false;
      cancelAutoClose();
    }
  });

  const DEFAULT_SUBMIT_ERROR =
    'Unable to submit your review. Please try again or contact your Administrator.';

  const getSubmitErrorMessage = (error: any): string => {
    const data = error?.originalError?.response?.data;
    const messages: unknown = Array.isArray(data) ? data : data?.error;
    if (Array.isArray(messages) && messages.length > 0) {
      return messages.join(' ');
    }
    return DEFAULT_SUBMIT_ERROR;
  };

  const submitReview = async (status: OrderReviewStatus) => {
    if (submitting.value) return;

    submitting.value = true;
    submitError.value = '';
    pendingStatus.value = status;

    try {
      const documentData = '';
      let supportingDocumentData = '';
      // When the order is signable, ignore any uploaded file so submission follows the signed path.
      if (selectedUpload.value && !props.canApprove) {
        const arrayBuffer = await selectedUpload.value.arrayBuffer();
        supportingDocumentData = arrayBufferToBase64(arrayBuffer);
      }

      const review: OrderReview = {
        comments: comments.value,
        status: status,
        signed:
          status === OrderReviewStatus.Approved ||
          (status === OrderReviewStatus.OrderMade && !supportingDocumentData), // Submitting an order without a supporting document is considered signed
        documentData,
        supportingDocumentData,
      };

      await props.reviewOrder(review);
      submitted.value = true;
      startAutoClose();
    } catch (error) {
      console.error('Order review submission failed:', error);
      submitError.value = getSubmitErrorMessage(error);
    } finally {
      submitting.value = false;
      pendingStatus.value = null;
    }
  };

  const startAutoClose = () => {
    cancelAutoClose();
    autoCloseSeconds.value = AUTO_CLOSE_SECONDS;
    autoCloseTimer = setInterval(() => {
      autoCloseSeconds.value -= 1;
      if (autoCloseSeconds.value <= 0) {
        cancelAutoClose();
        closeTab();
      }
    }, 1000);
  };

  const cancelAutoClose = () => {
    autoCloseSeconds.value = 0;
    if (autoCloseTimer) {
      clearInterval(autoCloseTimer);
      autoCloseTimer = null;
    }
  };

  const closeTab = () => {
    cancelAutoClose();
    window.close();

    // In some browsers, window.close() will not work if the tab was not opened via JavaScript.
    // Show a message to the user to close the tab manually.
    setTimeout(() => {
      if (!window.closed) {
        closeBlocked.value = true;
      }
    }, 100);
  };

  onBeforeUnmount(cancelAutoClose);

  const title = computed(() => {
    if (submitted.value) {
      return 'Review Submitted';
    }
    return isCurrentDeskOrder.value ? 'Review Application' : 'Review Order';
  });
</script>
