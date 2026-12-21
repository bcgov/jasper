<template>
  <div
    v-if="groups.length"
    class="notes-browser"
    :class="{ 'notes-browser--with-selection': selectedKey }"
  >
    <v-list density="compact">
      <template v-for="group in groups" :key="group.key">
        <button
          type="button"
          class="note-group-header"
          :aria-expanded="expandedGroups.includes(group.key)"
          :aria-controls="groupId(group.key)"
          @click="toggleGroup(group.key)"
        >
          <v-icon
            :icon="
              expandedGroups.includes(group.key)
                ? mdiChevronDown
                : mdiChevronRight
            "
            size="small"
            aria-hidden="true"
          />
          {{ group.label }}
        </button>
        <div
          :id="groupId(group.key)"
          v-show="expandedGroups.includes(group.key)"
          class="note-group-entries"
        >
          <v-list-item
            v-for="entry in group.notes"
            :key="entry.key"
            :class="[
              'mb-2',
              'note-list-item',
              {
                'note-list-item--active': selectedEntryKey
                  ? entry.key === selectedEntryKey
                  : entry.contextKey === selectedKey,
              },
            ]"
            rounded="lg"
            @click="select(group.key, entry.contextKey, entry.key)"
            @mouseenter="emit('hover', entry.contextKey)"
            @mouseleave="emit('hover', null)"
          >
            <v-list-item-title class="text-body-2 text-wrap">
              {{ entry.content }}
            </v-list-item-title>
            <v-list-item-subtitle class="text-wrap">
              {{ entry.context }}
            </v-list-item-subtitle>
          </v-list-item>
        </div>
      </template>
    </v-list>
  </div>
</template>

<script setup lang="ts">
  import { mdiChevronDown, mdiChevronRight } from '@mdi/js';
  import { ref, useId, watch } from 'vue';

  const props = defineProps<{
    groups: {
      key: string;
      label: string;
      notes: {
        key: string;
        contextKey: string;
        content: string;
        context: string;
      }[];
    }[];
    selectedKey: string | null;
    selectedEntryKey: string | null;
    disabled: boolean;
  }>();
  const emit = defineEmits<{
    select: [contextKey: string, entryKey: string];
    hover: [key: string | null];
  }>();
  const expandedGroups = ref<string[]>([]);
  const id = useId();

  watch(
    () => props.groups.map((group) => group.key),
    (keys, previousKeys = []) => {
      expandedGroups.value = keys.filter(
        (key) =>
          expandedGroups.value.includes(key) || !previousKeys.includes(key)
      );
    },
    { immediate: true }
  );

  function groupId(key: string) {
    return `${id}-${encodeURIComponent(key)}`;
  }

  function toggleGroup(key: string) {
    expandedGroups.value = expandedGroups.value.includes(key)
      ? expandedGroups.value.filter((expanded) => expanded !== key)
      : [...expandedGroups.value, key];
  }

  function select(groupKey: string, contextKey: string, entryKey: string) {
    if (props.disabled) return;
    expandedGroups.value = [groupKey];
    emit('select', contextKey, entryKey);
  }
</script>

<style scoped>
  .notes-browser {
    flex: 1 1 auto;
    min-height: 0;
    overflow-y: auto;
    margin: 0 12px 12px;
  }

  .notes-browser--with-selection {
    flex: 0 1 auto;
    max-height: 30%;
  }

  .note-list-item {
    border: 1px solid rgba(var(--v-border-color), 0.08);
    background: rgba(var(--v-theme-surface), 0.85);
    transition:
      transform 0.15s ease,
      box-shadow 0.15s ease,
      background 0.15s ease;
  }

  .note-list-item:hover {
    transform: translateY(-1px);
    background: rgba(var(--v-theme-primary), 0.06);
    box-shadow: 0 6px 18px rgba(0, 0, 0, 0.06);
  }

  .note-list-item--active {
    background: rgba(var(--v-theme-primary), 0.12) !important;
    border-color: rgba(var(--v-theme-primary), 0.3) !important;
  }

  .note-list-item--active:hover {
    background: rgba(var(--v-theme-primary), 0.18) !important;
  }

  .note-group-header {
    display: flex;
    align-items: center;
    gap: 0.25rem;
    width: 100%;
    border: 0;
    background: transparent;
    cursor: pointer;
    font-size: 0.75rem;
    font-weight: 600;
    color: rgba(var(--v-theme-on-surface), 0.6);
    text-align: left;
    text-transform: uppercase;
    letter-spacing: 0.5px;
    padding: 0rem 0.5rem 0.5rem;
  }

  .note-group-header:focus-visible {
    outline: 2px solid rgb(var(--v-theme-primary));
    outline-offset: 2px;
  }
</style>
