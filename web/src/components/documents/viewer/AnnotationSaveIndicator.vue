<template>
  <div
    v-if="visible"
    class="annotation-save-status d-flex align-center ga-2 pa-2 px-3 bg-surface rounded-sm elevation-2"
    :class="`annotation-save-status--${status}`"
    data-testid="annotation-save-status"
  >
    <v-progress-circular
      v-if="status === 'saving'"
      aria-hidden="true"
      indeterminate
      size="16"
      width="2"
    />
    {{ statusText }}
  </div>
</template>

<script setup lang="ts">
  import type { AnnotationSaveStatus } from '@/composables/useAnnotationPersistence';
  import { computed, ref, watch } from 'vue';

  const SAVED_STATUS_VISIBLE_MS = 3000; // 3 secs

  const props = defineProps<{ status: AnnotationSaveStatus }>();
  const visible = ref(false);
  const statusText = computed(() => {
    switch (props.status) {
      case 'saving':
        return 'Saving annotations...';
      case 'saved':
        return 'Annotations saved';
      case 'error':
        return 'Annotations not saved';
      default:
        return '';
    }
  });

  watch(
    () => props.status,
    (status, _previousStatus, onCleanup) => {
      visible.value = status !== 'idle';
      if (status === 'saved') {
        const timer = setTimeout(() => {
          visible.value = false;
        }, SAVED_STATUS_VISIBLE_MS);
        onCleanup(() => clearTimeout(timer));
      }
    },
    { immediate: true }
  );
</script>

<style scoped>
  .annotation-save-status {
    left: 50%;
    position: absolute;
    top: 0.75rem;
    transform: translateX(-50%);
    z-index: 1;
  }
  .annotation-save-status--saved {
    color: rgb(var(--v-theme-success));
  }
  .annotation-save-status--error {
    color: rgb(var(--v-theme-error));
  }
</style>
