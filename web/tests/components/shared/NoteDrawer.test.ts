import NoteDrawer from '@/components/shared/NoteDrawer.vue';
import { ArtifactType, NoteArtifact } from '@/types/UserArtifact';
import { shallowMount } from '@vue/test-utils';
import { defineComponent } from 'vue';
import { describe, expect, it, vi } from 'vitest';

const notes: NoteArtifact[] = [
  {
    id: 'later',
    artifactType: ArtifactType.NOTE,
    labels: {},
    content: 'Later',
    tags: [],
    createdDate: '2026-02-01T00:00:00Z',
  },
  {
    id: 'earlier',
    artifactType: ArtifactType.NOTE,
    labels: {},
    content: 'Earlier',
    tags: [],
    createdDate: '2026-01-01T00:00:00Z',
  },
];
const otherNote = { ...notes[0], id: 'other' };

const createWrapper = (editor?: string) =>
  shallowMount(NoteDrawer, {
    props: {
      open: true,
      groups: [
        {
          key: 'group-1',
          label: 'Group 1',
          notes: notes.map((note) => ({
            key: `record-1:${note.id}`,
            contextKey: 'record-1',
            context: 'Record 1',
            content: note.content,
            note,
          })),
        },
        {
          key: 'group-2',
          label: 'Group 2',
          notes: [
            {
              key: 'record-2:other',
              contextKey: 'record-2',
              context: 'Record 2',
              content: otherNote.content,
              note: otherNote,
            },
          ],
        },
      ],
      loading: false,
      saving: false,
      busy: false,
      selectedContextKey: 'record-1',
      selectedEntryKey: null,
      selectionVersion: 0,
      updateNote: vi.fn(),
      deleteNote: vi.fn(),
    },
    global: {
      renderStubDefaultSlot: true,
      stubs: {
        VNavigationDrawer: defineComponent({
          name: 'VNavigationDrawer',
          template: '<div><slot name="prepend" /><slot /></div>',
        }),
      },
    },
    slots: editor ? { editor } : {},
  });

describe('NoteDrawer', () => {
  it('sorts notes and shows only the selected entry for a generic context', async () => {
    const wrapper = createWrapper();
    const list = wrapper.findComponent({ name: 'NoteList' });
    expect(wrapper.text()).toContain('Notes(3)');
    expect(list.props('notes')).toEqual([notes[1], notes[0]]);

    await wrapper.setProps({ selectedEntryKey: 'record-1:later' });
    expect(list.props('notes')).toEqual([notes[0]]);

    await wrapper.setProps({
      selectedContextKey: 'record-2',
      selectedEntryKey: null,
    });
    expect(list.props('notes')).toEqual([otherNote]);
  });

  it('toggles the selected entry and emits selection of a different entry', async () => {
    const wrapper = createWrapper();
    await wrapper.setProps({ selectedEntryKey: 'record-1:earlier' });
    const browser = wrapper.findComponent({ name: 'NoteBrowser' });
    browser.vm.$emit('select', 'record-1', 'record-1:earlier');
    await wrapper.vm.$nextTick();
    expect(
      wrapper.findComponent({ name: 'NoteList' }).attributes('style')
    ).toContain('display: none');

    browser.vm.$emit('select', 'record-1', 'record-1:later');
    expect(wrapper.emitted('select')).toEqual([['record-1', 'record-1:later']]);
    await wrapper.setProps({
      selectedEntryKey: 'record-1:later',
      selectionVersion: 1,
    });
    expect(
      wrapper.findComponent({ name: 'NoteList' }).attributes('style') ?? ''
    ).not.toContain('display: none');
  });

  it('renders the supplied editor', () => {
    const wrapper = createWrapper('<div>Custom editor</div>');
    expect(wrapper.text()).toContain('Custom editor');
    expect(wrapper.findComponent({ name: 'NoteForm' }).exists()).toBe(false);
  });
});
