import { ArtifactService } from '@/services/ArtifactService';
import { CourtListAppearance } from '@/types/courtlist';
import { ArtifactType, NoteArtifact } from '@/types/UserArtifact';
import { ref } from 'vue';
import { getAppearanceKey, getNoteLabels } from './courtListNoteContext';

export function useCourtListNotes(service: ArtifactService) {
  const notesByAppearanceId = ref<Record<string, NoteArtifact[]>>({});
  const loading = ref(false);
  const saving = ref(false);
  const error = ref('');
  const loadError = ref('');
  let generation = 0;
  let currentAppearances: CourtListAppearance[] = [];

  async function load(appearances: CourtListAppearance[]) {
    currentAppearances = appearances;
    const currentGeneration = ++generation;
    notesByAppearanceId.value = {};
    error.value = '';
    loadError.value = '';
    loading.value = true;

    const files = new Map<
      string,
      NonNullable<ReturnType<typeof getNoteLabels>>
    >();
    for (const appearance of appearances) {
      const labels = getNoteLabels(appearance);
      if (labels) {
        files.set(
          JSON.stringify([labels.physicalFileId, labels.courtClassCd]),
          labels
        );
      }
    }

    const results: NoteArtifact[] = [];
    let failed = false;
    const fileLabels = [...files.values()];
    for (let i = 0; i < fileLabels.length; i += 5) {
      const batch = await Promise.allSettled(
        fileLabels.slice(i, i + 5).map((labels) =>
          service.searchArtifacts({
            artifactType: ArtifactType.NOTE,
            labelMatches: {
              physicalFileId: labels.physicalFileId,
              courtClassCd: labels.courtClassCd,
            },
          })
        )
      );
      if (currentGeneration !== generation) return;
      for (const result of batch) {
        if (result.status === 'rejected') {
          failed = true;
          console.error('Unable to load court list notes', result.reason);
        } else {
          results.push(
            ...result.value.filter(
              (artifact): artifact is NoteArtifact =>
                artifact.artifactType === ArtifactType.NOTE
            )
          );
        }
      }
    }

    const byAppearance: Record<string, NoteArtifact[]> = {};
    for (const appearance of appearances) {
      const labels = getNoteLabels(appearance);
      if (!labels) continue;
      byAppearance[getAppearanceKey(appearance)] = results.filter(
        (note) =>
          note.labels.appearanceId === labels.appearanceId &&
          note.labels.physicalFileId === labels.physicalFileId &&
          note.labels.courtClassCd === labels.courtClassCd &&
          note.labels.division === labels.division
      );
    }
    notesByAppearanceId.value = byAppearance;
    loadError.value = failed
      ? 'Some notes could not be loaded. Retry before making changes.'
      : '';
    loading.value = false;
  }

  async function create(
    appearance: CourtListAppearance,
    content: string,
    tags: string[]
  ) {
    const labels = getNoteLabels(appearance);
    if (!labels) {
      error.value =
        'This appearance is missing information required to save notes.';
      return false;
    }
    const currentGeneration = generation;
    error.value = '';
    saving.value = true;
    try {
      const note = await service.createArtifact<NoteArtifact>({
        artifactType: ArtifactType.NOTE,
        labels,
        content,
        tags,
      });
      if (currentGeneration === generation) {
        const key = getAppearanceKey(appearance);
        notesByAppearanceId.value[key] = [
          note,
          ...(notesByAppearanceId.value[key] ?? []),
        ];
      } else {
        await load(currentAppearances);
      }
      return true;
    } catch (cause) {
      console.error('Unable to create note', cause);
      error.value = 'The note could not be saved. Please try again.';
      return false;
    } finally {
      saving.value = false;
    }
  }

  async function update(appearanceId: string, note: NoteArtifact) {
    if (!note.id) {
      error.value = 'This note cannot be updated because its ID is missing.';
      return false;
    }
    const currentGeneration = generation;
    error.value = '';
    saving.value = true;
    try {
      const updated = await service.updateArtifact(note.id, note);
      if (currentGeneration === generation) {
        notesByAppearanceId.value[appearanceId] = (
          notesByAppearanceId.value[appearanceId] ?? []
        ).map((item) => (item.id === note.id ? updated : item));
      } else {
        await load(currentAppearances);
      }
      return true;
    } catch (cause) {
      console.error('Unable to update note', cause);
      error.value = 'The note could not be updated. Please try again.';
      return false;
    } finally {
      saving.value = false;
    }
  }

  async function remove(appearanceId: string, id: string) {
    const currentGeneration = generation;
    error.value = '';
    saving.value = true;
    try {
      await service.deleteArtifact(id);
      if (currentGeneration === generation) {
        notesByAppearanceId.value[appearanceId] = (
          notesByAppearanceId.value[appearanceId] ?? []
        ).filter((note) => note.id !== id);
      } else {
        await load(currentAppearances);
      }
      return true;
    } catch (cause) {
      console.error('Unable to delete note', cause);
      error.value = 'The note could not be deleted. Please try again.';
      return false;
    } finally {
      saving.value = false;
    }
  }

  return {
    notesByAppearanceId,
    loading,
    saving,
    error,
    loadError,
    load,
    create,
    update,
    remove,
  };
}
