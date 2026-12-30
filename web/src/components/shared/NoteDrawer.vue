<template>
  <v-btn
    v-if="(total > 0 || loading) && !open"
    class="notes-launcher"
    :loading="loading"
    :aria-busy="loading"
    :aria-label="loading ? 'Loading notes' : 'Open notes'"
    color="primary"
    size="large"
    icon
    rounded="circle"
    elevation="8"
    @click="emit('open-browser')"
    @mouseenter="emit('launcher-hover', true)"
    @mouseleave="emit('launcher-hover', false)"
  >
    <v-badge :content="total" color="error" floating rounded="lg">
      <v-icon :icon="mdiNoteTextOutline" rounded="lg" />
    </v-badge>
  </v-btn>

  <v-navigation-drawer
    v-model="open"
    location="left"
    permanent
    width="400"
    class="notes-drawer"
  >
    <template #prepend>
      <div class="drawer-prepend">
        <v-btn
          :icon="mdiClose"
          variant="text"
          color="primary"
          :disabled="saving"
          @click.stop="open = false"
        />
        <div class="text-subtitle-2 font-weight-bold">Notes({{ total }})</div>
      </div>
    </template>

    <div class="drawer-body">
      <slot name="alerts" :collapsed="collapsed" />
      <NoteBrowser
        :groups="groups"
        :selected-key="collapsed ? null : selectedContextKey"
        :selected-entry-key="collapsed ? null : selectedEntryKey"
        :disabled="saving"
        @select="selectEntry"
        @hover="emit('hover', $event)"
      />
      <slot name="context" :collapsed="collapsed" />

      <NoteList
        v-if="selectedContextKey && displayedNotes.length"
        v-show="!collapsed"
        :key="selectionVersion"
        :notes="displayedNotes"
        :busy="busy"
        :saving="saving"
        :update-note="updateNote"
        :delete-note="deleteNote"
        @edit="emit('edit')"
      />

      <v-divider v-if="selectedContextKey" v-show="!collapsed" class="mx-3" />
      <v-card
        v-if="selectedContextKey"
        v-show="!collapsed"
        class="mx-3 mb-3 pa-2 add-note-card"
        rounded="xl"
        elevation="0"
      >
        <slot name="editor" />
      </v-card>
    </div>
  </v-navigation-drawer>
</template>

<script setup lang="ts">
  import { NoteArtifact } from '@/types/UserArtifact';
  import { compareNoteCreation } from '@/utils/noteUtils';
  import { mdiClose, mdiNoteTextOutline } from '@mdi/js';
  import { computed, watch } from 'vue';
  import NoteBrowser from './NoteBrowser.vue';
  import NoteList from './NoteList.vue';

  const open = defineModel<boolean>('open', { required: true });
  const collapsed = defineModel<boolean>('collapsed', { default: false });
  const props = defineProps<{
    groups: {
      key: string;
      label: string;
      notes: {
        key: string;
        contextKey: string;
        content: string;
        context: string;
        note: NoteArtifact;
      }[];
    }[];
    loading: boolean;
    saving: boolean;
    busy: boolean;
    selectedContextKey: string | null;
    selectedEntryKey: string | null;
    selectionVersion: number;
    updateNote: (note: NoteArtifact) => Promise<boolean>;
    deleteNote: (id: string) => Promise<boolean>;
  }>();
  const emit = defineEmits<{
    'open-browser': [];
    'launcher-hover': [hovered: boolean];
    hover: [contextKey: string | null];
    select: [contextKey: string, entryKey: string];
    edit: [];
  }>();

  const entries = computed(() => props.groups.flatMap((group) => group.notes));
  const total = computed(() => entries.value.length);
  const displayedNotes = computed(() =>
    entries.value
      .filter(
        (entry) =>
          entry.contextKey === props.selectedContextKey &&
          (!props.selectedEntryKey || entry.key === props.selectedEntryKey)
      )
      .map((entry) => entry.note)
      .sort(compareNoteCreation)
  );

  watch(
    () => props.selectionVersion,
    () => {
      collapsed.value = false;
    }
  );

  function selectEntry(contextKey: string, entryKey: string) {
    if (props.saving) return;
    if (entryKey === props.selectedEntryKey) {
      const nextCollapsed = !collapsed.value;
      collapsed.value = nextCollapsed;
      if (nextCollapsed) emit('hover', null);
    } else {
      emit('select', contextKey, entryKey);
    }
  }
</script>

<style scoped>
  .notes-drawer {
    display: flex;
    flex-direction: column;
    overflow: hidden;
    border-right: 1px solid rgba(var(--v-border-color), 0.08);
  }

  .notes-drawer :deep(.v-navigation-drawer__content) {
    min-height: 0;
    overflow-y: auto;
    scrollbar-gutter: stable;
  }

  .notes-launcher {
    position: fixed;
    left: 20px;
    bottom: 20px;
    z-index: 1005;
  }

  .drawer-prepend {
    display: flex;
    align-items: center;
    gap: 0.5rem;
    padding: 0.75rem 0.75rem 0.25rem;
  }

  .drawer-body {
    display: flow-root;
  }

  .add-note-card {
    flex-shrink: 0;
    border: 1px solid rgba(var(--v-border-color), 0.08);
    background: rgba(var(--v-theme-surface), 0.95);
  }
</style>
