<template>
  <v-container class="overflow-y-auto px-3 pt-0 notes-scroll-area">
    <v-card
      v-for="note in notes"
      :key="note.id"
      class="mb-2 note-card"
      rounded="xl"
      elevation="0"
    >
      <v-card-text>
        <NoteForm
          v-if="editingNoteId === note.id"
          v-model:content="editingNoteText"
          v-model:tags="editingNoteTags"
          editing
          :disabled="saving"
          :save-disabled="busy"
          @cancel="cancelEdit"
          @save="saveEdit"
        />
        <template v-else>
          <div class="d-flex align-center justify-space-between mb-1">
            <div class="text-caption text-grey">{{ formatDate(note) }}</div>
            <div class="d-flex ga-1">
              <v-btn
                size="x-small"
                variant="text"
                icon
                :disabled="busy || !note.id"
                @click="startEdit(note)"
              >
                <v-icon :icon="mdiPencilOutline" />
              </v-btn>
              <v-btn
                size="x-small"
                variant="text"
                icon
                :disabled="busy || !note.id"
                @click="handleDelete(note.id)"
              >
                <v-icon :icon="mdiDeleteOutline" />
              </v-btn>
            </div>
          </div>
          <div class="text-body-2 note-html">{{ note.content }}</div>
          <div v-if="note.tags?.length" class="d-flex flex-wrap ga-1 mt-2">
            <v-chip v-for="tag in note.tags" :key="tag" size="small">
              {{ tag }}
            </v-chip>
          </div>
        </template>
      </v-card-text>
    </v-card>
  </v-container>
</template>

<script setup lang="ts">
  import { useNoteDraft } from '@/composables/useNoteDraft';
  import { NoteArtifact } from '@/types/UserArtifact';
  import { mdiDeleteOutline, mdiPencilOutline } from '@mdi/js';
  import { ref } from 'vue';
  import NoteForm from './NoteForm.vue';

  const props = defineProps<{
    notes: NoteArtifact[];
    busy: boolean;
    saving: boolean;
    updateNote: (note: NoteArtifact) => Promise<boolean>;
    deleteNote: (id: string) => Promise<boolean>;
  }>();
  const emit = defineEmits<{ edit: [] }>();
  const editingNoteId = ref<string | null>(null);
  const {
    content: editingNoteText,
    tags: editingNoteTags,
    replace: replaceEditingNote,
    reset: resetEditingNote,
    save: saveEditingNote,
  } = useNoteDraft();

  function formatDate(note: NoteArtifact) {
    const date = note.updatedDate || note.createdDate;
    return date ? new Date(date).toLocaleString() : '';
  }

  function startEdit(note: NoteArtifact) {
    if (!note.id) return;
    editingNoteId.value = note.id;
    replaceEditingNote({ content: note.content, tags: note.tags ?? [] });
    emit('edit');
  }

  function cancelEdit() {
    editingNoteId.value = null;
    resetEditingNote();
  }

  async function saveEdit() {
    const note = props.notes.find((item) => item.id === editingNoteId.value);
    if (!note) return;
    const saved = await saveEditingNote((draft) =>
      props.updateNote({ ...note, ...draft })
    );
    if (saved && editingNoteId.value === note.id) cancelEdit();
  }

  async function handleDelete(id?: string) {
    if (!id) return;
    if ((await props.deleteNote(id)) && editingNoteId.value === id) {
      cancelEdit();
    }
  }
</script>

<style scoped>
  .notes-scroll-area {
    flex: 0 1 auto;
    min-height: 0;
  }

  .note-card {
    border: 1px solid rgba(var(--v-border-color), 0.08);
    background: rgba(var(--v-theme-surface), 0.95);
  }

  .note-html {
    white-space: pre-wrap;
  }
</style>
