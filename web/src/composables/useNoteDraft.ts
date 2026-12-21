import { ref, watch } from 'vue';

interface NoteDraft {
  content: string;
  tags: string[];
}

export function useNoteDraft() {
  const content = ref('');
  const tags = ref<string[]>([]);
  let revision = 0;

  watch([content, tags], () => revision++, { deep: true, flush: 'sync' });

  function replace(draft: NoteDraft) {
    content.value = draft.content;
    tags.value = [...draft.tags];
  }

  function reset() {
    replace({ content: '', tags: [] });
  }

  async function save(persist: (draft: NoteDraft) => Promise<boolean>) {
    const trimmedContent = content.value.trim();
    if (!trimmedContent) return false;

    const savedRevision = revision;
    const saved = await persist({
      content: trimmedContent,
      tags: tags.value.map((tag) => tag.trim()).filter(Boolean),
    });
    if (saved && revision === savedRevision) reset();
    return saved;
  }

  return { content, tags, replace, reset, save };
}
