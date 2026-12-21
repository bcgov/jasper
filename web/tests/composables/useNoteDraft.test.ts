import { useNoteDraft } from '@/composables/useNoteDraft';
import { describe, expect, it, vi } from 'vitest';

describe('useNoteDraft', () => {
  it('saves normalized content and tags, then clears the draft', async () => {
    const draft = useNoteDraft();
    const persist = vi.fn().mockResolvedValue(true);
    draft.replace({
      content: '  A note  ',
      tags: [' urgent ', '  ', 'review'],
    });

    expect(await draft.save(persist)).toBe(true);
    expect(persist).toHaveBeenCalledWith({
      content: 'A note',
      tags: ['urgent', 'review'],
    });
    expect(draft.content.value).toBe('');
    expect(draft.tags.value).toEqual([]);
  });

  it('does not save blank content and retains a draft after a failed save', async () => {
    const draft = useNoteDraft();
    const persist = vi.fn().mockResolvedValue(false);
    draft.replace({ content: '  ', tags: ['tag'] });
    expect(await draft.save(persist)).toBe(false);
    expect(persist).not.toHaveBeenCalled();

    draft.content.value = 'Unsaved';
    expect(await draft.save(persist)).toBe(false);
    expect(draft.content.value).toBe('Unsaved');
    expect(draft.tags.value).toEqual(['tag']);
  });

  it('does not clear a draft changed while a save is pending', async () => {
    const draft = useNoteDraft();
    draft.replace({ content: 'First', tags: [] });
    let finish!: (saved: boolean) => void;
    const pending = draft.save(
      () => new Promise<boolean>((resolve) => (finish = resolve))
    );
    draft.replace({ content: 'Another draft', tags: ['new'] });
    finish(true);
    expect(await pending).toBe(true);
    expect(draft.content.value).toBe('Another draft');
    expect(draft.tags.value).toEqual(['new']);
  });
});
