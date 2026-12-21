import NoteBrowser from '@/components/shared/NoteBrowser.vue';
import { shallowMount } from '@vue/test-utils';
import { describe, expect, it } from 'vitest';
import { defineComponent, nextTick, ref } from 'vue';

const container = defineComponent({ template: '<div><slot /></div>' });

const groups = [
  {
    key: 'group',
    label: 'Documents',
    notes: [
      {
        key: 'note',
        contextKey: 'document-1',
        content: 'A note',
        context: 'Document',
      },
    ],
  },
  {
    key: 'other-group',
    label: 'Other documents',
    notes: [
      {
        key: 'other-note',
        contextKey: 'document-2',
        content: 'Another note',
        context: 'Another document',
      },
    ],
  },
];

const createWrapper = (disabled: boolean, noteGroups = groups) =>
  shallowMount(NoteBrowser, {
    props: {
      groups: noteGroups,
      selectedKey: null,
      selectedEntryKey: null,
      disabled,
    },
    global: {
      stubs: {
        VList: container,
        VListItem: container,
        VListItemTitle: container,
        VListItemSubtitle: container,
      },
    },
  });

describe('NoteBrowser', () => {
  it('emits context selection and hover without assuming a court-list context', async () => {
    const wrapper = createWrapper(false);
    const entry = wrapper.find('.note-list-item');
    expect(entry.exists()).toBe(true);
    expect(wrapper.text()).toContain('A note');
    expect(wrapper.findComponent({ name: 'VExpansionPanels' }).exists()).toBe(
      false
    );
    await entry.trigger('mouseenter');
    await entry.trigger('mouseleave');
    await entry.trigger('click');
    expect(wrapper.emitted('hover')).toEqual([['document-1'], [null]]);
    expect(wrapper.emitted('select')).toEqual([['document-1', 'note']]);

    const disabledWrapper = createWrapper(true);
    await disabledWrapper.find('.note-list-item').trigger('click');
    expect(disabledWrapper.emitted('select')).toBeUndefined();
  });

  it('toggles groups and collapses the other groups when a note is selected', async () => {
    const wrapper = createWrapper(false);
    const headers = wrapper.findAll('.note-group-header');
    const entries = wrapper.findAll('.note-group-entries');
    expect(headers.map((header) => header.attributes('aria-expanded'))).toEqual(
      ['true', 'true']
    );

    await headers[1].trigger('click');
    expect(headers[1].attributes('aria-expanded')).toBe('false');
    expect(entries[1].attributes('style')).toContain('display: none');
    await headers[1].trigger('click');
    expect(headers[1].attributes('aria-expanded')).toBe('true');

    await wrapper.findAll('.note-list-item')[0].trigger('click');
    expect(headers[0].attributes('aria-expanded')).toBe('true');
    expect(headers[1].attributes('aria-expanded')).toBe('false');
    expect(entries[1].attributes('style')).toContain('display: none');
    expect(wrapper.emitted('select')).toEqual([['document-1', 'note']]);
  });

  it('keeps existing groups collapsed when new groups arrive', async () => {
    const noteGroups = ref([groups[0]]);
    const wrapper = createWrapper(false, noteGroups.value);
    await wrapper.find('.note-group-header').trigger('click');
    noteGroups.value.push(groups[1]);
    await nextTick();
    expect(
      wrapper
        .findAll('.note-group-header')
        .map((header) => header.attributes('aria-expanded'))
    ).toEqual(['false', 'true']);
  });
});
