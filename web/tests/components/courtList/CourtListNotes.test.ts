import CourtList from '@/components/courtlist/CourtList.vue';
import { ArtifactService } from '@/services/ArtifactService';
import { IHttpService } from '@/services/HttpService';
import { ArtifactType, NoteArtifact } from '@/types/UserArtifact';
import { flushPromises, shallowMount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent } from 'vue';

vi.mock('vue-router', () => ({
  useRoute: () => ({ query: {} }),
  useRouter: () => ({ replace: vi.fn() }),
}));

const appearance = {
  appearanceId: 'appearance-1',
  physicalFileId: 'file-1',
  courtClassCd: 'C',
  courtDivisionCd: 'I',
  scheduleNoteTxt: 'Court schedule information',
  appearanceTm: '10:00 AM',
};

const existingNote: NoteArtifact = {
  id: 'note-1',
  artifactType: ArtifactType.NOTE,
  labels: {
    physicalFileId: 'file-1',
    courtClassCd: 'C',
    division: 'I',
    appearanceId: 'appearance-1',
  },
  content: 'Call counsel',
  tags: ['urgent'],
};

const createWrapper = (service: ArtifactService) =>
  shallowMount(CourtList, {
    global: {
      provide: { artifactService: service, courtListService: {} },
      renderStubDefaultSlot: true,
      stubs: {
        CourtListNotes: false,
        NoteDrawer: false,
        NoteBrowser: false,
        NoteForm: false,
        NoteList: false,
        VNavigationDrawer: defineComponent({
          name: 'VNavigationDrawer',
          props: ['modelValue'],
          template:
            '<div v-if="modelValue"><slot name="prepend" /><slot /></div>',
        }),
        VTextarea: defineComponent({
          name: 'VTextarea',
          props: ['modelValue', 'disabled'],
          emits: ['update:modelValue'],
          template: '<textarea :disabled="disabled" />',
        }),
        VCombobox: defineComponent({
          name: 'VCombobox',
          props: ['modelValue', 'disabled'],
          emits: ['update:modelValue'],
          template: '<div />',
        }),
        VBtn: defineComponent({
          name: 'VBtn',
          props: ['disabled', 'loading'],
          template: '<button :disabled="disabled"><slot /></button>',
        }),
      },
    },
  });

const showCourtList = async (
  wrapper: ReturnType<typeof createWrapper>,
  appearances = [appearance]
) => {
  wrapper
    .findComponent({ name: 'CourtListSearch' })
    .vm.$emit('courtListSearched', {
      succeeded: true,
      payload: {
        items: [
          {
            appearances,
            courtRoomDetails: [{ isAM: 'Y', adjudicatorDetails: [] }],
          },
        ],
      },
    });
  await flushPromises();
};

describe('court list notes drawer', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  it('shows loading on the floating launcher instead of inline page text', async () => {
    const service = new ArtifactService({} as IHttpService);
    let finish!: (notes: NoteArtifact[]) => void;
    vi.spyOn(service, 'searchArtifacts').mockReturnValue(
      new Promise<NoteArtifact[]>((resolve) => {
        finish = resolve;
      })
    );
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    const launcher = wrapper.findComponent('.notes-launcher');
    expect(launcher.props('loading')).toBe(true);
    expect(launcher.attributes('aria-label')).toBe('Loading notes');
    expect(wrapper.text()).not.toContain('Loading notes...');

    finish([existingNote]);
    await flushPromises();
    expect(launcher.props('loading')).toBe(false);
    expect(launcher.attributes('aria-label')).toBe('Open notes');
  });

  it('hides the floating launcher when loading completes without any notes', async () => {
    const service = new ArtifactService({} as IHttpService);
    let finish!: (notes: NoteArtifact[]) => void;
    vi.spyOn(service, 'searchArtifacts').mockReturnValue(
      new Promise<NoteArtifact[]>((resolve) => {
        finish = resolve;
      })
    );
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    expect(wrapper.findComponent('.notes-launcher').props('loading')).toBe(
      true
    );
    finish([]);
    await flushPromises();
    expect(wrapper.find('.notes-launcher').exists()).toBe(false);
  });

  it.each([
    ['I', 'Civil'],
    ['R', 'Criminal'],
    ['X', 'X'],
  ])(
    'shows the appearance context for division %s',
    async (division, label) => {
      const service = new ArtifactService({} as IHttpService);
      vi.spyOn(service, 'searchArtifacts').mockResolvedValue([]);
      const selected = {
        ...appearance,
        courtDivisionCd: division,
        justinNo: 'criminal-1',
        styleOfCause: 'Example case',
        courtFileNumber: 'case-1',
        appearanceSequenceNumber: '2',
        appearanceDt: '2026-12-01',
        courtRoomCd: '101',
        appearanceReasonCd: 'Hearing',
        appearanceStatusCd: 'Scheduled',
      };
      const wrapper = createWrapper(service);
      await showCourtList(wrapper, [selected]);
      wrapper
        .findComponent({ name: 'CourtListTable' })
        .vm.$emit('open-notes', selected);
      await flushPromises();

      const card = wrapper.find('.context-card');
      expect(card.text()).toContain('Example case');
      for (const value of [
        'File #',
        'case-1',
        'Appearance #',
        '2',
        'Date',
        '2026-12-01',
        'Time',
        '10:00 AM',
        'Room',
        '101',
        'Reason',
        'Hearing',
        'Scheduled',
      ]) {
        expect(card.text()).toContain(value);
      }
      expect(card.text()).toContain(label);
    }
  );

  it('orders notes by appearance number, then creation time rather than update time', async () => {
    const service = new ArtifactService({} as IHttpService);
    const firstAppearance = { ...appearance, appearanceSequenceNumber: '2' };
    const laterAppearance = {
      ...appearance,
      appearanceId: 'appearance-2',
      appearanceSequenceNumber: '10',
    };
    const older = {
      ...existingNote,
      createdDate: '2026-12-01T10:00:00Z',
      updatedDate: '2026-12-21T10:00:00Z',
    };
    const newer = {
      ...existingNote,
      id: 'note-2',
      createdDate: '2026-12-02T10:00:00Z',
    };
    const later = {
      ...existingNote,
      id: 'note-3',
      labels: { ...existingNote.labels, appearanceId: 'appearance-2' },
      createdDate: '2026-11-01T10:00:00Z',
    };
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      later,
      newer,
      older,
    ]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper, [laterAppearance, firstAppearance]);
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', firstAppearance);
    await flushPromises();
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    expect(
      browser
        .props('groups')[0]
        .notes.map((entry: { note: NoteArtifact }) => entry.note.id)
    ).toEqual(['note-1', 'note-2', 'note-3']);
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      older,
      newer,
    ]);
  });

  it('only shows the editor after an appearance is selected in the browser', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([existingNote]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);

    await wrapper.find('button.notes-launcher').trigger('click');
    await flushPromises();
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    expect(browser.props('groups')[0].notes).toHaveLength(1);
    expect(wrapper.findComponent({ name: 'NoteForm' }).exists()).toBe(false);
    expect(wrapper.text()).not.toContain('Save Note');

    const key = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    browser.vm.$emit('select', key, `${key}-note-1`);
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteForm' }).exists()).toBe(true);
    expect(wrapper.text()).toContain('Save Note');
  });

  it('collapses the selected note on a second click and restores its draft', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      existingNote,
      { ...existingNote, id: 'note-2', content: 'Another note' },
    ]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    await wrapper.find('button.notes-launcher').trigger('click');
    await flushPromises();
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    const appearanceKey = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    const firstNoteKey = `${appearanceKey}-note-1`;
    const secondNoteKey = `${appearanceKey}-note-2`;

    browser.vm.$emit('select', appearanceKey, firstNoteKey);
    await flushPromises();
    wrapper
      .findComponent({ name: 'VTextarea' })
      .vm.$emit('update:modelValue', 'Draft');
    await flushPromises();
    browser.vm.$emit('select', appearanceKey, firstNoteKey);
    await flushPromises();
    expect(wrapper.find('.add-note-card').attributes('style')).toContain(
      'display: none'
    );

    browser.vm.$emit('select', appearanceKey, firstNoteKey);
    await flushPromises();
    expect(
      wrapper.findComponent({ name: 'VTextarea' }).props('modelValue')
    ).toBe('Draft');
    await wrapper.findAll('button[size="x-small"]')[0].trigger('click');
    wrapper
      .findComponent({ name: 'VTextarea' })
      .vm.$emit('update:modelValue', 'Unsaved edit');
    await flushPromises();
    browser.vm.$emit('select', appearanceKey, firstNoteKey);
    await flushPromises();
    expect(
      wrapper.findComponent({ name: 'NoteList' }).attributes('style')
    ).toContain('display: none');
    browser.vm.$emit('select', appearanceKey, firstNoteKey);
    await flushPromises();
    expect(
      wrapper.findComponent({ name: 'VTextarea' }).props('modelValue')
    ).toBe('Unsaved edit');
    browser.vm.$emit('select', appearanceKey, secondNoteKey);
    await flushPromises();
    expect(
      wrapper.find('.add-note-card').attributes('style') ?? ''
    ).not.toContain('display: none');
    expect(browser.props('selectedEntryKey')).toBe(secondNoteKey);
    browser.vm.$emit('select', appearanceKey, secondNoteKey);
    await flushPromises();
    expect(wrapper.find('.add-note-card').attributes('style')).toContain(
      'display: none'
    );
  });

  it('clears the row highlight when a note is collapsed and restores it on reopening', async () => {
    const service = new ArtifactService({} as IHttpService);
    const anotherAppearance = { ...appearance, appearanceId: 'appearance-2' };
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      existingNote,
      {
        ...existingNote,
        id: 'note-2',
        labels: { ...existingNote.labels, appearanceId: 'appearance-2' },
      },
    ]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper, [appearance, anotherAppearance]);
    await wrapper.find('button.notes-launcher').trigger('click');
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    const table = wrapper.findComponent({ name: 'CourtListTable' });
    const firstKey = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    const secondKey = JSON.stringify(['I', 'C', 'file-1', 'appearance-2']);

    browser.vm.$emit('select', firstKey, `${firstKey}-note-1`);
    browser.vm.$emit('hover', firstKey);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBe(firstKey);

    browser.vm.$emit('select', firstKey, `${firstKey}-note-1`);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBeNull();

    browser.vm.$emit('hover', secondKey);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBe(secondKey);
    browser.vm.$emit('hover', null);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBeNull();

    browser.vm.$emit('select', firstKey, `${firstKey}-note-1`);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBe(firstKey);

    table.vm.$emit('open-notes', anotherAppearance);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBe(secondKey);
  });

  it('opens for an appearance without notes and saves a tagged note', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([]);
    const create = vi
      .spyOn(service, 'createArtifact')
      .mockResolvedValue(existingNote);
    const wrapper = createWrapper(service);
    const anotherAppearance = { ...appearance, appearanceId: 'appearance-2' };
    await showCourtList(wrapper, [appearance, anotherAppearance]);
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', appearance);
    await flushPromises();

    expect(wrapper.text()).toContain(
      'Court schedule note: Court schedule information'
    );
    const drawer = wrapper.findComponent({ name: 'VNavigationDrawer' });
    expect(drawer.props('modelValue')).toBe(true);
    wrapper
      .findAllComponents({ name: 'VTextarea' })[0]
      .vm.$emit('update:modelValue', 'Call counsel');
    wrapper
      .findAllComponents({ name: 'VCombobox' })[0]
      .vm.$emit('update:modelValue', ['urgent']);
    await flushPromises();
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', anotherAppearance);
    await flushPromises();
    expect(
      wrapper.findComponent({ name: 'VTextarea' }).props('modelValue')
    ).toBe('');
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', appearance);
    await flushPromises();
    expect(
      wrapper.findComponent({ name: 'VTextarea' }).props('modelValue')
    ).toBe('Call counsel');
    expect(
      wrapper.findComponent({ name: 'VCombobox' }).props('modelValue')
    ).toEqual(['urgent']);
    const saveButton = wrapper
      .findAllComponents({ name: 'VBtn' })
      .find((button) => button.text() === 'Save Note');
    expect(saveButton?.attributes('disabled')).toBeUndefined();
    await saveButton?.trigger('click');
    await flushPromises();

    expect(create).toHaveBeenCalledWith({
      artifactType: ArtifactType.NOTE,
      labels: {
        physicalFileId: 'file-1',
        courtClassCd: 'C',
        division: 'I',
        appearanceId: 'appearance-1',
      },
      content: 'Call counsel',
      tags: ['urgent'],
    });
    expect(wrapper.text()).toContain('Call counsel');
  });

  it('loads notes into the matching row and permits editing and deletion', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([existingNote]);
    const update = vi.spyOn(service, 'updateArtifact').mockResolvedValue({
      ...existingNote,
      content: 'Updated',
      tags: ['review'],
    });
    const remove = vi.spyOn(service, 'deleteArtifact').mockResolvedValue();
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    const table = wrapper.findComponent({ name: 'CourtListTable' });
    expect(Object.values(table.props('notesByAppearanceId')).flat()).toEqual([
      existingNote,
    ]);

    table.vm.$emit('open-notes', appearance);
    await flushPromises();
    expect(wrapper.text()).toContain('Call counsel');
    const noteActions = wrapper.findAll('button[size="x-small"]');
    expect(noteActions).toHaveLength(2);
    await noteActions[0].trigger('click');
    const textareas = wrapper.findAllComponents({ name: 'VTextarea' });
    textareas[0].vm.$emit('update:modelValue', 'Updated');
    wrapper
      .findAllComponents({ name: 'VCombobox' })[0]
      .vm.$emit('update:modelValue', ['review']);
    await flushPromises();
    await wrapper
      .findAll('button')
      .find((button) => button.text() === 'Save')
      ?.trigger('click');
    await flushPromises();
    expect(update).toHaveBeenCalledWith('note-1', {
      ...existingNote,
      content: 'Updated',
      tags: ['review'],
    });
    expect(wrapper.text()).toContain('Updated');

    await wrapper.findAll('button[size="x-small"]')[1].trigger('click');
    await flushPromises();
    expect(remove).toHaveBeenCalledWith('note-1');
    expect(wrapper.text()).not.toContain('Updated');
  });

  it('shows only the chosen note and returns to the remaining notes after deletion', async () => {
    const service = new ArtifactService({} as IHttpService);
    const secondNote = {
      ...existingNote,
      id: 'note-2',
      content: 'Second note',
    };
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      existingNote,
      secondNote,
    ]);
    vi.spyOn(service, 'deleteArtifact').mockResolvedValue();
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', appearance);
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      existingNote,
      secondNote,
    ]);

    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    const key = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    browser.vm.$emit('select', key, `${key}-note-1`);
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      existingNote,
    ]);
    browser.vm.$emit('select', key, `${key}-note-2`);
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      secondNote,
    ]);

    await wrapper.findAll('button[size="x-small"]')[1].trigger('click');
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      existingNote,
    ]);
    expect(browser.props('selectedEntryKey')).toBeNull();
  });

  it('keeps the selected note visible when creating another note', async () => {
    const service = new ArtifactService({} as IHttpService);
    const createdNote = { ...existingNote, id: 'note-2', content: 'New note' };
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([existingNote]);
    vi.spyOn(service, 'createArtifact').mockResolvedValue(createdNote);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    await wrapper.find('button.notes-launcher').trigger('click');
    await flushPromises();
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    const key = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    browser.vm.$emit('select', key, `${key}-note-1`);
    await flushPromises();

    wrapper
      .findComponent({ name: 'VTextarea' })
      .vm.$emit('update:modelValue', 'New note');
    await flushPromises();
    await wrapper
      .findAll('button')
      .find((button) => button.text() === 'Save Note')
      ?.trigger('click');
    await flushPromises();
    expect(wrapper.findComponent({ name: 'NoteList' }).props('notes')).toEqual([
      existingNote,
    ]);
    expect(
      browser
        .props('groups')[0]
        .notes.map((note: { content: string }) => note.content)
    ).toEqual(['Call counsel', 'New note']);
  });

  it('switches appearances from the note browser and discards an unfinished edit', async () => {
    const service = new ArtifactService({} as IHttpService);
    const anotherAppearance = { ...appearance, appearanceId: 'appearance-2' };
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([
      existingNote,
      {
        ...existingNote,
        id: 'note-2',
        labels: { ...existingNote.labels, appearanceId: 'appearance-2' },
        content: 'Second note',
      },
    ]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper, [appearance, anotherAppearance]);
    const table = wrapper.findComponent({ name: 'CourtListTable' });
    table.vm.$emit('open-notes', appearance);
    await flushPromises();
    await wrapper.findAll('button[size="x-small"]')[0].trigger('click');
    wrapper
      .findComponent({ name: 'VTextarea' })
      .vm.$emit('update:modelValue', 'Unfinished edit');
    await flushPromises();

    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    expect(browser.props('groups')[0].notes).toHaveLength(2);
    const firstKey = JSON.stringify(['I', 'C', 'file-1', 'appearance-1']);
    const secondKey = JSON.stringify(['I', 'C', 'file-1', 'appearance-2']);
    browser.vm.$emit('hover', secondKey);
    await flushPromises();
    expect(table.props('highlightAppearanceId')).toBe(secondKey);
    browser.vm.$emit('select', secondKey, `${secondKey}-note-2`);
    await flushPromises();
    expect(wrapper.text()).toContain('Second note');

    browser.vm.$emit('select', firstKey, `${firstKey}-note-1`);
    await flushPromises();
    expect(wrapper.text()).toContain('Call counsel');
    expect(wrapper.text()).not.toContain('Unfinished edit');
    expect(
      wrapper.findComponent({ name: 'VTextarea' }).props('modelValue')
    ).toBe('');
  });

  it('keeps an edited note open when updating fails', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([existingNote]);
    vi.spyOn(service, 'updateArtifact').mockRejectedValue(new Error('offline'));
    const consoleError = vi
      .spyOn(console, 'error')
      .mockImplementation(() => {});
    try {
      const wrapper = createWrapper(service);
      await showCourtList(wrapper);
      wrapper
        .findComponent({ name: 'CourtListTable' })
        .vm.$emit('open-notes', appearance);
      await flushPromises();
      await wrapper.findAll('button[size="x-small"]')[0].trigger('click');
      const textarea = wrapper.findComponent({ name: 'VTextarea' });
      textarea.vm.$emit('update:modelValue', 'Unsaved edit');
      await flushPromises();
      await wrapper
        .findAll('button')
        .find((button) => button.text() === 'Save')
        ?.trigger('click');
      await flushPromises();
      expect(wrapper.text()).toContain('The note could not be updated');
      expect(textarea.props('modelValue')).toBe('Unsaved edit');
    } finally {
      consoleError.mockRestore();
    }
  });

  it('retries failed note retrieval and reloads notes on a new court list', async () => {
    const service = new ArtifactService({} as IHttpService);
    const search = vi
      .spyOn(service, 'searchArtifacts')
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValue([existingNote]);
    const consoleError = vi
      .spyOn(console, 'error')
      .mockImplementation(() => {});
    try {
      const wrapper = createWrapper(service);
      await showCourtList(wrapper);
      expect(wrapper.text()).toContain('Some notes could not be loaded');
      await wrapper
        .findAll('button')
        .find((button) => button.text() === 'Retry')
        ?.trigger('click');
      await flushPromises();
      expect(wrapper.text()).not.toContain('Some notes could not be loaded');
      expect(search).toHaveBeenCalledTimes(2);

      wrapper
        .findComponent({ name: 'CourtListTable' })
        .vm.$emit('open-notes', appearance);
      await flushPromises();
      expect(wrapper.text()).toContain('Call counsel');
      await showCourtList(wrapper);
      expect(
        wrapper.findComponent({ name: 'VNavigationDrawer' }).props('modelValue')
      ).toBe(false);
      expect(search).toHaveBeenCalledTimes(3);
    } finally {
      consoleError.mockRestore();
    }
  });

  it.each([
    ['missing response', undefined],
    ['failed search', { succeeded: false, errors: ['Search failed'] }],
    ['empty result', { succeeded: true, payload: { items: [] } }],
  ])('clears notes after a %s', async (_description, response) => {
    const service = new ArtifactService({} as IHttpService);
    const search = vi
      .spyOn(service, 'searchArtifacts')
      .mockResolvedValue([existingNote]);
    const wrapper = createWrapper(service);
    await showCourtList(wrapper);
    wrapper
      .findComponent({ name: 'CourtListTable' })
      .vm.$emit('open-notes', appearance);
    await flushPromises();
    expect(wrapper.text()).toContain('Call counsel');

    wrapper
      .findComponent({ name: 'CourtListSearch' })
      .vm.$emit('courtListSearched', response);
    await flushPromises();

    expect(
      wrapper.findComponent({ name: 'VNavigationDrawer' }).props('modelValue')
    ).toBe(false);
    expect(wrapper.text()).not.toContain('Call counsel');
    expect(search).toHaveBeenCalledOnce();
  });

  it('keeps unsaved content available when creating a note fails', async () => {
    const service = new ArtifactService({} as IHttpService);
    vi.spyOn(service, 'searchArtifacts').mockResolvedValue([]);
    vi.spyOn(service, 'createArtifact').mockRejectedValue(new Error('offline'));
    const consoleError = vi
      .spyOn(console, 'error')
      .mockImplementation(() => {});
    try {
      const wrapper = createWrapper(service);
      await showCourtList(wrapper);
      wrapper
        .findComponent({ name: 'CourtListTable' })
        .vm.$emit('open-notes', appearance);
      await flushPromises();
      const textarea = wrapper.findComponent({ name: 'VTextarea' });
      textarea.vm.$emit('update:modelValue', 'Unsaved content');
      await flushPromises();
      await wrapper
        .findAll('button')
        .find((button) => button.text() === 'Save Note')
        ?.trigger('click');
      await flushPromises();
      expect(wrapper.text()).toContain('The note could not be saved');
      expect(textarea.props('modelValue')).toBe('Unsaved content');
    } finally {
      consoleError.mockRestore();
    }
  });
});
