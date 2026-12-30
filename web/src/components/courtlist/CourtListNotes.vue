<template>
  <slot
    :notes-by-appearance-id="notesByAppearanceId"
    :highlight-appearance-id="activeHighlightAppearanceId"
    :launcher-hovered="launcherHovered"
    :open-notes="openNotesDrawer"
    :notes-loading="notesLoading"
    :notes-load-error="notesLoadError"
    :load-notes="loadNotes"
  />

  <NoteDrawer
    v-model:open="showNotesDrawer"
    v-model:collapsed="noteDetailsCollapsed"
    :groups="groupedNotes"
    :loading="notesLoading"
    :saving="notesSaving"
    :busy="notesBusy"
    :selected-context-key="selectedAppearanceKey"
    :selected-entry-key="selectedBrowserNoteKey"
    :selection-version="noteSelectionVersion"
    :update-note="updateNote"
    :delete-note="deleteNote"
    @open-browser="openNotesBrowser"
    @launcher-hover="launcherHovered = $event"
    @hover="hoveredAppearanceId = $event"
    @select="focusNoteEntry"
    @edit="notesError = ''"
  >
    <template #alerts="{ collapsed }">
      <v-alert v-if="notesError" v-show="!collapsed" type="error" class="ma-3">
        {{ notesError }}
      </v-alert>
      <v-alert
        v-if="selectedNoteAppearance && !selectedNoteLabels"
        v-show="!collapsed"
        type="warning"
        class="ma-3"
      >
        Notes are unavailable because this appearance is missing required file
        information.
      </v-alert>
      <v-alert
        v-if="selectedNoteAppearance?.scheduleNoteTxt"
        v-show="!collapsed"
        type="info"
        class="ma-3"
      >
        Court schedule note: {{ selectedNoteAppearance.scheduleNoteTxt }}
      </v-alert>
    </template>
    <template #context="{ collapsed }">
      <v-card
        v-show="!collapsed"
        flat
        class="mx-3 mb-2 pa-3 context-card"
        rounded="xl"
        v-if="selectedNoteContext"
      >
        <div class="text-body-1 font-weight-bold mb-2">
          {{ selectedNoteContext.primaryName }}
        </div>
        <v-row dense>
          <v-col
            v-for="field in selectedNoteContext.fields"
            :key="field.label"
            cols="6"
          >
            <div class="text-caption text-medium-emphasis">
              {{ field.label }}
            </div>
            <div class="text-body-2">{{ field.value }}</div>
          </v-col>
          <v-col cols="12">
            <div class="d-flex flex-wrap ga-2 mt-2">
              <v-chip size="small" color="primary" variant="tonal">
                {{ selectedNoteContext.division }}
              </v-chip>
              <v-chip size="small" color="secondary" variant="tonal">
                {{ selectedNoteContext.status }}
              </v-chip>
            </div>
          </v-col>
        </v-row>
      </v-card>
    </template>
    <template #editor>
      <NoteForm
        v-model:content="newNote"
        v-model:tags="newNoteTags"
        :disabled="!canSaveNote"
        @save="saveNote"
      />
    </template>
  </NoteDrawer>
</template>

<script setup lang="ts">
  import NoteDrawer from '@/components/shared/NoteDrawer.vue';
  import NoteForm from '@/components/shared/NoteForm.vue';
  import { useNoteDraft } from '@/composables/useNoteDraft';
  import { ArtifactService } from '@/services';
  import { CourtListAppearance } from '@/types/courtlist';
  import { NoteArtifact } from '@/types/UserArtifact';
  import { compareNoteCreation } from '@/utils/noteUtils';
  import { computed, inject, ref, watch } from 'vue';
  import { getAppearanceKey, getNoteLabels } from './courtListNoteContext';
  import { useCourtListNotes } from './useCourtListNotes';

  const props = defineProps<{
    appearances: CourtListAppearance[];
  }>();
  const launcherHovered = ref(false);
  const showNotesDrawer = ref(false);
  const hoveredAppearanceId = ref<string | null>(null);
  const selectedNoteAppearance = ref<CourtListAppearance | null>(null);
  const selectedBrowserNoteKey = ref<string | null>(null);
  const noteDetailsCollapsed = ref(false);
  const noteSelectionVersion = ref(0);
  const {
    content: newNote,
    tags: newNoteTags,
    replace: replaceNewNote,
    save: saveNewNote,
  } = useNoteDraft();
  const noteDrafts = ref<Record<string, { content: string; tags: string[] }>>(
    {}
  );
  const artifactService = inject<ArtifactService>('artifactService');
  if (!artifactService) {
    throw new Error('Artifact service is undefined.');
  }
  const {
    notesByAppearanceId,
    loading: notesLoading,
    saving: notesSaving,
    error: notesError,
    loadError: notesLoadError,
    load: loadArtifacts,
    create: createArtifact,
    update: updateArtifact,
    remove: removeArtifact,
  } = useCourtListNotes(artifactService);

  const selectedNoteContext = computed(() => {
    const appearance = selectedNoteAppearance.value;
    if (!appearance) {
      return null;
    }

    const divisionMap: Record<string, string> = {
      R: 'Criminal',
      I: 'Civil',
      F: 'Family',
      S: 'Small Claims',
      Y: 'Youth',
      T: 'Tickets',
    };

    return {
      primaryName:
        appearance.accusedNm ||
        appearance.styleOfCause ||
        'Selected appearance',
      fields: [
        {
          label: 'File #',
          value:
            appearance.courtFileNumber || appearance.aslCourtFileNumber || '-',
        },
        {
          label: 'Appearance #',
          value: appearance.appearanceSequenceNumber || '-',
        },
        { label: 'Date', value: appearance.appearanceDt || '-' },
        { label: 'Time', value: appearance.appearanceTm || '-' },
        { label: 'Room', value: appearance.courtRoomCd || '-' },
        {
          label: 'Reason',
          value:
            appearance.appearanceReasonDsc ||
            appearance.appearanceReasonCd ||
            '-',
        },
      ],
      division:
        divisionMap[appearance.courtDivisionCd] || appearance.courtDivisionCd,
      status:
        appearance.appearanceStatusDsc || appearance.appearanceStatusCd || '-',
    };
  });

  const selectedAppearanceKey = computed(() =>
    selectedNoteAppearance.value
      ? getAppearanceKey(selectedNoteAppearance.value)
      : null
  );
  const selectedNoteLabels = computed(() =>
    selectedNoteAppearance.value
      ? getNoteLabels(selectedNoteAppearance.value)
      : null
  );
  const notesBusy = computed(
    () => notesLoading.value || notesSaving.value || notesLoadError.value !== ''
  );
  const canSaveNote = computed(
    () => !notesBusy.value && selectedNoteLabels.value !== null
  );
  const selectNoteAppearance = (appearance: CourtListAppearance | null) => {
    const previous = selectedNoteAppearance.value;
    if (previous) {
      noteDrafts.value[getAppearanceKey(previous)] = {
        content: newNote.value,
        tags: [...newNoteTags.value],
      };
    }
    selectedNoteAppearance.value = appearance;
    selectedBrowserNoteKey.value = null;
    noteDetailsCollapsed.value = false;
    const draft = appearance
      ? noteDrafts.value[getAppearanceKey(appearance)]
      : undefined;
    replaceNewNote(draft ?? { content: '', tags: [] });
    noteSelectionVersion.value++;
    notesError.value = '';
  };

  const activeHighlightAppearanceId = computed(
    () =>
      hoveredAppearanceId.value ||
      (noteDetailsCollapsed.value ? null : selectedAppearanceKey.value)
  );

  const appearancesById = computed(() => {
    const map: Record<string, CourtListAppearance> = {};
    for (const appearance of props.appearances) {
      map[getAppearanceKey(appearance)] = appearance;
    }
    return map;
  });

  const groupedNotes = computed(() => {
    const entries = Object.entries(notesByAppearanceId.value).flatMap(
      ([appearanceId, notes]) => {
        const appearance = appearancesById.value[appearanceId];
        const context =
          appearance?.accusedNm ||
          appearance?.styleOfCause ||
          appearance?.courtFileNumber ||
          appearance?.appearanceId ||
          'Appearance';

        return notes.map((note) => ({
          note,
          content: note.content,
          key: `${appearanceId}-${note.id}`,
          contextKey: appearanceId,
          context,
          fileNumber:
            appearance?.courtFileNumber ||
            appearance?.aslCourtFileNumber ||
            'No File #',
          appearanceSequence: appearance?.appearanceSequenceNumber ?? '',
        }));
      }
    );
    const groups = new Map<string, typeof entries>();
    for (const note of entries) {
      const notes = groups.get(note.fileNumber) ?? [];
      notes.push(note);
      groups.set(note.fileNumber, notes);
    }
    return Array.from(groups, ([fileNumber, notes]) => ({
      key: fileNumber,
      label: fileNumber,
      notes: notes.sort(
        (first, second) =>
          first.appearanceSequence.localeCompare(
            second.appearanceSequence,
            undefined,
            { numeric: true }
          ) ||
          first.contextKey.localeCompare(second.contextKey) ||
          compareNoteCreation(first.note, second.note)
      ),
    }));
  });

  watch(showNotesDrawer, (isOpen) => {
    if (!isOpen) {
      hoveredAppearanceId.value = null;
      selectNoteAppearance(null);
      launcherHovered.value = false;
    }
  });

  const loadNotes = () => loadArtifacts(props.appearances);

  const openNotesBrowser = () => {
    selectNoteAppearance(null);
    showNotesDrawer.value = true;
  };

  const openNotesDrawer = (appearance: CourtListAppearance) => {
    if (notesSaving.value) return;
    selectNoteAppearance(appearance);
    showNotesDrawer.value = true;
    hoveredAppearanceId.value = getAppearanceKey(appearance);
  };

  const focusNoteEntry = (appearanceId: string, noteKey: string) => {
    if (notesSaving.value) return;
    const appearance = appearancesById.value[appearanceId];
    if (!appearance) {
      return;
    }

    selectNoteAppearance(appearance);
    selectedBrowserNoteKey.value = noteKey;
    hoveredAppearanceId.value = appearanceId;
  };

  const updateNote = async (note: NoteArtifact) => {
    if (!selectedAppearanceKey.value) {
      notesError.value = 'Select an appearance before updating a note.';
      return false;
    }
    return updateArtifact(selectedAppearanceKey.value, note);
  };

  const deleteNote = async (id: string) => {
    const appearanceKey = selectedAppearanceKey.value;
    if (!appearanceKey) {
      notesError.value = 'Select an appearance before deleting a note.';
      return false;
    }
    const deleted = await removeArtifact(appearanceKey, id);
    if (
      deleted &&
      selectedAppearanceKey.value === appearanceKey &&
      selectedBrowserNoteKey.value === `${appearanceKey}-${id}`
    ) {
      selectedBrowserNoteKey.value = null;
    }
    return deleted;
  };

  const saveNote = () => {
    const appearance = selectedNoteAppearance.value;
    if (!appearance) return;
    return saveNewNote(({ content, tags }) =>
      createArtifact(appearance, content, tags)
    );
  };

  watch(
    () => props.appearances,
    () => {
      showNotesDrawer.value = false;
      selectNoteAppearance(null);
      noteDrafts.value = {};
      void loadNotes();
    },
    { immediate: true }
  );
</script>

<style scoped>
  .context-card {
    flex-shrink: 0;
    border: 1px solid rgba(var(--v-border-color), 0.08);
    background: rgba(var(--v-theme-surface), 0.95);
  }
</style>
