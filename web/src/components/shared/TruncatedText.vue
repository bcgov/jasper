<template>
  <v-tooltip
    :disabled="!text"
    :open-on-hover="false"
    :open-on-focus="false"
    :close-on-content-click="false"
    open-on-click
    interactive
    max-width="500px"
  >
    <template #activator="{ props }">
      <button
        v-bind="props"
        type="button"
        class="truncated-text__activator"
        :style="{ maxWidth }"
        :disabled="!text"
        @click.stop
        @keydown.enter.stop
        @keydown.space.stop
        @keyup.enter.stop
        @keyup.space.stop
      >
        <span class="truncated-text__label">{{ text }}</span>
      </button>
    </template>

    <span class="truncated-text__content">{{ text }}</span>
  </v-tooltip>
</template>

<script setup lang="ts">
  withDefaults(defineProps<{ text: string; maxWidth?: string }>(), {
    maxWidth: '250px',
  });
</script>

<style scoped>
  .truncated-text__activator {
    display: inline-block;
    appearance: none;
    background: none;
    border: 0;
    padding: 0;
    color: inherit;
    font: inherit;
    text-align: inherit;
    cursor: pointer;
  }

  .truncated-text__activator:focus-visible {
    outline: 2px solid currentColor;
    outline-offset: 2px;
  }

  .truncated-text__label {
    display: block;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }

  .truncated-text__content {
    overflow-wrap: anywhere;
    white-space: pre-wrap;
    user-select: text;
  }
</style>
