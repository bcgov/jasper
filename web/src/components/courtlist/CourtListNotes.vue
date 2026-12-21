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

  <v-btn
    v-if="(hasAnyNotes || notesLoading) && !showNotesDrawer"
    class="notes-launcher"
    :loading="notesLoading"
    :aria-busy="notesLoading"
    :aria-label="notesLoading ? 'Loading notes' : 'Open notes'"
    color="primary"
    size="large"
    icon
    rounded="circle"
    elevation="8"
    @click="
      () => {
        selectNoteAppearance(null);
        showNotesDrawer = true;
      }
    "
    @mouseenter="launcherHovered = true"
    @mouseleave="launcherHovered = false"
  >
    <v-badge :content="totalNotesCount" color="error" floating rounded="lg">
      <v-icon :icon="mdiNoteTextOutline" rounded="lg" />
    </v-badge>
  </v-btn>

  <v-navigation-drawer
    v-model="showNotesDrawer"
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
          :disabled="notesSaving"
          @click.stop="showNotesDrawer = false"
        />
        <div class="drawer-prepend-copy">
          <div class="text-subtitle-2 font-weight-bold">
            Notes({{ totalNotesCount }})
          </div>
        </div>
      </div>
    </template>

    <template #default>
      <div class="drawer-body">
        <v-alert
          v-if="notesError"
          v-show="!noteDetailsCollapsed"
          type="error"
          class="ma-3"
        >
          {{ notesError }}
        </v-alert>
        <v-alert
          v-if="
            selectedNoteAppearance && !getNoteLabels(selectedNoteAppearance)
          "
          v-show="!noteDetailsCollapsed"
          type="warning"
          class="ma-3"
        >
          Notes are unavailable because this appearance is missing required file
          information.
        </v-alert>
        <v-alert
          v-if="selectedNoteAppearance?.scheduleNoteTxt"
          v-show="!noteDetailsCollapsed"
          type="info"
          class="ma-3"
        >
          Court schedule note: {{ selectedNoteAppearance.scheduleNoteTxt }}
        </v-alert>
        <NoteBrowser
          :groups="groupedNotes"
          :selected-key="noteDetailsCollapsed ? null : selectedAppearanceKey"
          :selected-entry-key="
            noteDetailsCollapsed ? null : selectedBrowserNoteKey
          "
          :disabled="notesSaving"
          @select="focusNoteEntry"
          @hover="hoveredAppearanceId = $event"
        />

        <v-card
          v-show="!noteDetailsCollapsed"
          flat
          class="mx-3 mb-2 pa-3 context-card"
          rounded="xl"
          v-if="selectedNoteContext"
        >
          <template v-if="selectedNoteContext">
            <div class="text-body-1 font-weight-bold mb-2">
              {{ selectedNoteContext.primaryName }}
            </div>
            <v-row dense>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">File #</div>
                <div class="text-body-2">
                  {{ selectedNoteContext.fileNumber }}
                </div>
              </v-col>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">
                  Appearance #
                </div>
                <div class="text-body-2">
                  {{ selectedNoteContext.appearanceNumber }}
                </div>
              </v-col>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">Date</div>
                <div class="text-body-2">{{ selectedNoteContext.date }}</div>
              </v-col>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">Time</div>
                <div class="text-body-2">{{ selectedNoteContext.time }}</div>
              </v-col>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">Room</div>
                <div class="text-body-2">{{ selectedNoteContext.room }}</div>
              </v-col>
              <v-col cols="6">
                <div class="text-caption text-medium-emphasis">Reason</div>
                <div class="text-body-2">{{ selectedNoteContext.reason }}</div>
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
          </template>
        </v-card>

        <NoteList
          v-if="selectedNoteAppearance && displayedNotes.length"
          v-show="!noteDetailsCollapsed"
          :key="noteSelectionVersion"
          :notes="displayedNotes"
          :busy="notesBusy"
          :saving="notesSaving"
          :update-note="updateNote"
          :delete-note="deleteNote"
          @edit="notesError = ''"
        />

        <v-divider
          v-if="selectedNoteAppearance"
          v-show="!noteDetailsCollapsed"
          class="mx-3"
        />

        <v-card
          v-if="selectedNoteAppearance"
          v-show="!noteDetailsCollapsed"
          class="mx-3 mb-3 pa-2 add-note-card"
          rounded="xl"
          elevation="0"
        >
          <NoteForm
            v-model:content="newNote"
            v-model:tags="newNoteTags"
            :disabled="!canSaveNote"
            @save="saveNote"
          />
        </v-card>
      </div>
    </template>
  </v-navigation-drawer>
</template>

<script setup lang="ts">
  import NoteBrowser from '@/components/shared/NoteBrowser.vue';
  import NoteForm from '@/components/shared/NoteForm.vue';
  import NoteList from '@/components/shared/NoteList.vue';
  import { useNoteDraft } from '@/composables/useNoteDraft';
  import { ArtifactService } from '@/services';
  import { CourtListAppearance } from '@/types/courtlist';
  import { NoteArtifact } from '@/types/UserArtifact';
  import { mdiClose, mdiNoteTextOutline } from '@mdi/js';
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

    const primaryName =
      appearance.accusedNm || appearance.styleOfCause || 'Selected appearance';

    const fileNumber =
      appearance.courtFileNumber || appearance.aslCourtFileNumber;

    return {
      primaryName,
      fileNumber: fileNumber || '-',
      appearanceNumber: appearance.appearanceSequenceNumber || '-',
      date: appearance.appearanceDt || '-',
      time: appearance.appearanceTm || '-',
      room: appearance.courtRoomCd || '-',
      reason:
        appearance.appearanceReasonDsc || appearance.appearanceReasonCd || '-',
      division:
        divisionMap[appearance.courtDivisionCd] || appearance.courtDivisionCd,
      status:
        appearance.appearanceStatusDsc || appearance.appearanceStatusCd || '-',
    };
  });

  const currentNotes = computed(() => {
    const appearance = selectedNoteAppearance.value;
    if (!appearance) {
      return [];
    }

    return [
      ...(notesByAppearanceId.value[getAppearanceKey(appearance)] ?? []),
    ].sort(compareNoteCreation);
  });

  function compareNoteCreation(first: NoteArtifact, second: NoteArtifact) {
    const firstDate = Date.parse(first.createdDate ?? '');
    const secondDate = Date.parse(second.createdDate ?? '');
    const difference =
      (Number.isFinite(firstDate) ? firstDate : Infinity) -
      (Number.isFinite(secondDate) ? secondDate : Infinity);
    return difference || (first.id ?? '').localeCompare(second.id ?? '');
  }

  const displayedNotes = computed(() => {
    if (!selectedBrowserNoteKey.value || !selectedNoteAppearance.value) {
      return currentNotes.value;
    }
    const appearanceKey = getAppearanceKey(selectedNoteAppearance.value);
    return currentNotes.value.filter(
      (note) => `${appearanceKey}-${note.id}` === selectedBrowserNoteKey.value
    );
  });

  const notesBusy = computed(
    () => notesLoading.value || notesSaving.value || !!notesLoadError.value
  );
  const canSaveNote = computed(
    () =>
      !notesBusy.value &&
      !!selectedNoteAppearance.value &&
      !!getNoteLabels(selectedNoteAppearance.value)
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

  const selectedAppearanceKey = computed(() =>
    selectedNoteAppearance.value
      ? getAppearanceKey(selectedNoteAppearance.value)
      : null
  );
  const activeHighlightAppearanceId = computed(
    () => hoveredAppearanceId.value || selectedAppearanceKey.value
  );

  const appearancesById = computed(() => {
    const map: Record<string, CourtListAppearance> = {};
    for (const appearance of props.appearances) {
      map[getAppearanceKey(appearance)] = appearance;
    }
    return map;
  });

  const allNotes = computed(() => {
    return Object.entries(notesByAppearanceId.value).flatMap(
      ([appearanceId, notes]) => {
        const appearance = appearancesById.value[appearanceId];
        const context =
          appearance?.accusedNm ||
          appearance?.styleOfCause ||
          appearance?.courtFileNumber ||
          appearance?.appearanceId ||
          'Appearance';

        return notes.map((note) => ({
          ...note,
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
  });

  const groupedNotes = computed(() => {
    const groups = new Map<string, typeof allNotes.value>();
    for (const note of allNotes.value) {
      const fileNum = note.fileNumber;
      if (!groups.has(fileNum)) {
        groups.set(fileNum, []);
      }
      groups.get(fileNum)!.push(note);
    }
    return Array.from(groups.entries()).map(([fileNumber, notes]) => ({
      key: fileNumber,
      label: fileNumber,
      notes: notes.sort(
        (first, second) =>
          first.appearanceSequence.localeCompare(
            second.appearanceSequence,
            undefined,
            {
              numeric: true,
            }
          ) ||
          first.contextKey.localeCompare(second.contextKey) ||
          compareNoteCreation(first, second)
      ),
    }));
  });

  const totalNotesCount = computed(() => allNotes.value.length);

  const hasAnyNotes = computed(() => totalNotesCount.value > 0);

  watch(showNotesDrawer, (isOpen) => {
    if (!isOpen) {
      hoveredAppearanceId.value = null;
      selectNoteAppearance(null);
      launcherHovered.value = false;
    }
  });

  const loadNotes = () => loadArtifacts(props.appearances);

  const openNotesDrawer = (appearance: CourtListAppearance) => {
    if (notesSaving.value) return;
    selectNoteAppearance(appearance);
    showNotesDrawer.value = true;
    hoveredAppearanceId.value = getAppearanceKey(appearance);
  };

  const focusNoteEntry = (appearanceId: string, noteKey: string) => {
    if (notesSaving.value) return;
    if (selectedBrowserNoteKey.value === noteKey) {
      noteDetailsCollapsed.value = !noteDetailsCollapsed.value;
      return;
    }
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

  .drawer-prepend-copy {
    min-width: 0;
  }

  .drawer-body {
    display: flow-root;
  }

  .context-card,
  .add-note-card {
    flex-shrink: 0;
    border: 1px solid rgba(var(--v-border-color), 0.08);
    background: rgba(var(--v-theme-surface), 0.95);
  }
</style>
