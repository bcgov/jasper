import FamilyDeskOrderDetails from '@/components/documents/FamilyDeskOrderDetails.vue';
import type { OrderTermTemplate } from '@/types/OrderTermTemplate';
import type { Editor } from '@tiptap/core';
import { DOMWrapper, flushPromises, mount } from '@vue/test-utils';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent, nextTick } from 'vue';
import draggable from 'vuedraggable';
import { components, createVuetify } from 'vuetify/dist/vuetify.js';
import { aliases, mdi } from 'vuetify/iconsets/mdi-svg';

// The Vuetify bundle lets Vitest load the real components without CSS imports.
const { VAlert, VBtn, VIcon, VList, VListItem, VMenu } = components;
const vuetify = createVuetify({
  components: { VAlert, VBtn, VIcon, VList, VListItem, VMenu },
  icons: { defaultSet: 'mdi', aliases, sets: { mdi } },
  defaults: {
    VMenu: {
      locationStrategy: 'static',
      scrollStrategy: 'none',
      transition: false,
    },
  },
});

const mountedForms = new Set<() => void>();
beforeEach(() => {
  if (!('visualViewport' in globalThis)) {
    vi.stubGlobal('visualViewport', null);
  }
});

afterEach(() => {
  try {
    for (const unmount of mountedForms) unmount();
  } finally {
    vi.unstubAllGlobals();
    vi.useRealTimers();
    vi.restoreAllMocks();
  }
});

const VTextarea = defineComponent({
  props: { disabled: Boolean, modelValue: String },
  emits: ['update:modelValue'],
  template: '<div />',
});

const VCheckbox = defineComponent({
  props: { disabled: Boolean, modelValue: Boolean },
  emits: ['update:modelValue'],
  template: '<div />',
});

const template = Object.freeze({
  id: 'template-1',
  termCode: 'D23',
  termPart: 'Test part',
  termTopic: 'Test topic',
  termTitle: 'File a copy',
  termText:
    '<p><strong>File</strong> by [date].</p><ol><li>Keep a copy.</li></ol>' +
    '<p><em>[Drafting note: confirm the date.]</em></p>',
});
const templateText =
  'File by [date].\n1. Keep a copy.\n[Drafting note: confirm the date.]';

type Editable = HTMLElement & { editor: Editor };

function mountForm(
  templates: Promise<OrderTermTemplate[]> = Promise.resolve([])
) {
  const getOrderTermTemplates = vi.fn(() => templates);
  const wrapper = mount(FamilyDeskOrderDetails, {
    attachTo: document.body,
    global: {
      provide: { orderService: { getOrderTermTemplates } },
      components: { VTextarea, VCheckbox },
      plugins: [vuetify],
    },
  });
  const activator = () =>
    wrapper.get<HTMLButtonElement>('button[aria-haspopup="menu"]');
  const menu = () =>
    new DOMWrapper(document.body).get(
      `[id="${activator().attributes('aria-controls')}"] [role="menu"]`
    );
  const menuItems = () => menu().findAll<HTMLElement>('[role="menuitem"]');
  const comments = wrapper.getComponent(VTextarea);
  const clerk = wrapper.getComponent(VCheckbox);
  const list = wrapper.getComponent(draggable);
  const unmount = () => {
    wrapper.unmount();
    mountedForms.delete(unmount);
  };
  mountedForms.add(unmount);
  const editors = () => wrapper.findAll<Editable>('[role="textbox"]');
  const terms = () => list.findAll<Editable>('[role="textbox"]');
  const addButton = () =>
    wrapper.get<HTMLButtonElement>('[aria-label="Add term"]');
  const deleteButton = (position: number) =>
    list.get<HTMLButtonElement>(`[aria-label="Delete term ${position}"]`);
  const add = async () => {
    await addButton().trigger('click');
    await flushPromises();
  };
  const insertFirstTemplate = async () => {
    await activator().trigger('click');
    await menuItems()[0].trigger('click');
    await flushPromises();
  };
  const reverseTerms = async () => {
    list.vm.$emit('update:modelValue', [...list.props('modelValue')].reverse());
    await nextTick();
  };

  return {
    wrapper,
    getOrderTermTemplates,
    activator,
    menuItems,
    comments,
    clerk,
    list,
    editors,
    terms,
    addButton,
    deleteButton,
    add,
    insertFirstTemplate,
    reverseTerms,
    unmount,
  };
}

describe('FamilyDeskOrderDetails', () => {
  it('starts with an empty valid form and loads templates in server order', async () => {
    const second = { ...template, id: 'template-2', termCode: 'D1' };
    const { wrapper, activator, menuItems, getOrderTermTemplates, terms } =
      mountForm(Promise.resolve([template, second]));

    expect(activator().attributes('aria-busy')).toBe('true');
    expect(activator().element.disabled).toBe(true);
    await flushPromises();
    expect(activator().attributes('aria-busy')).toBeUndefined();
    expect(activator().element.disabled).toBe(false);
    expect(getOrderTermTemplates).toHaveBeenCalledTimes(1);
    await activator().trigger('click');
    expect(menuItems().map((item) => item.text())).toEqual([
      'D23 \u2014 File a copy',
      'D1 \u2014 File a copy',
    ]);
    expect(terms()).toHaveLength(0);
    expect(wrapper.vm.validate()).toBe(true);
    expect(wrapper.vm.getValues()).toEqual({
      comments: '',
      deskOrderDetails: {
        reasons: '',
        directions: '',
        orderTerms: [],
        isClerkToSign: false,
      },
    });
  });

  it('shows an unavailable menu item when there are no predefined terms', async () => {
    const { activator, menuItems, terms } = mountForm();
    await flushPromises();
    await activator().trigger('click');

    const [emptyItem] = menuItems();
    expect(emptyItem.text()).toBe('No predefined terms available');
    expect(emptyItem.attributes('aria-disabled')).toBe('true');
    await emptyItem.trigger('click');
    expect(terms()).toHaveLength(0);
  });

  it('ignores printable keys on the activator and in the open menu, and dismisses on Escape', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { activator, menuItems, terms } = mountForm(
      Promise.resolve([template])
    );
    await flushPromises();
    const button = activator();
    button.element.focus();
    await button.trigger('keydown', { key: 'D' });
    expect(terms()).toHaveLength(0);
    expect(button.attributes('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button.element);

    await button.trigger('keydown', { key: 'ArrowDown' });
    await vi.runAllTimersAsync();
    const [item] = menuItems();
    expect(document.activeElement).toBe(item.element);
    for (const key of ['D', '2', '3']) {
      await item.trigger('keydown', { key });
    }
    expect(terms()).toHaveLength(0);
    expect(button.attributes('aria-expanded')).toBe('true');
    expect(document.activeElement).toBe(item.element);

    await item.trigger('keydown', { key: 'Escape' });
    expect(button.attributes('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button.element);
    expect(terms()).toHaveLength(0);
  });

  it('preserves entered content when templates fail to load and still allows manual entry', async () => {
    let rejectTemplates!: (error: Error) => void;
    const pending = new Promise<OrderTermTemplate[]>((_, reject) => {
      rejectTemplates = reject;
    });
    const error = new Error('Unavailable');
    const logError = vi.spyOn(console, 'error').mockImplementation(() => {});
    const { wrapper, activator, editors, terms, add } = mountForm(pending);
    await flushPromises();
    editors()[0].element.editor.commands.setContent('<p>Before failure.</p>');
    await add();
    terms()[0].element.editor.commands.setContent('<p>First manual term.</p>');

    rejectTemplates(error);
    await flushPromises();
    expect(logError).toHaveBeenCalledWith(
      'Failed to load predefined order terms',
      error
    );
    expect(wrapper.text()).toContain('Predefined terms could not be loaded');
    expect(activator().element.disabled).toBe(true);
    expect(activator().attributes('aria-busy')).toBeUndefined();
    await activator().trigger('click');
    await activator().trigger('keydown', { key: 'ArrowDown' });
    expect(activator().attributes('aria-expanded')).toBe('false');
    expect(terms()).toHaveLength(1);
    editors()[1].element.editor.commands.setContent('<p>After failure.</p>');
    await add();
    terms()[1].element.editor.commands.setContent('<p>Second manual term.</p>');
    expect(wrapper.vm.getValues().deskOrderDetails).toEqual({
      reasons: 'Before failure.',
      directions: 'After failure.',
      orderTerms: ['First manual term.', 'Second manual term.'],
      isClerkToSign: false,
    });
  });

  it('inserts one independent formatted copy per click or Enter and keeps the activator unchanged', async () => {
    // Vue uses timestamps when the keyboard-generated click bubbles.
    vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
    const { wrapper, activator, insertFirstTemplate, menuItems, terms } =
      mountForm(Promise.resolve([template]));
    await flushPromises();
    await insertFirstTemplate();
    expect(terms()).toHaveLength(1);
    expect(activator().attributes('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(terms()[0].element);
    await vi.runAllTimersAsync();

    activator().element.focus();
    await activator().trigger('keydown', { key: 'ArrowDown' });
    await vi.runAllTimersAsync();
    const [item] = menuItems();
    expect(document.activeElement).toBe(item.element);
    await item.trigger('keydown', { key: 'Enter' });
    await flushPromises();
    await vi.runAllTimersAsync();
    expect(terms()).toHaveLength(2);
    expect(activator().attributes('aria-expanded')).toBe('false');
    expect(activator().text()).toBe('Insert a term');

    const [first, second] = terms();
    expect(first.get('strong').text()).toBe('File');
    expect(first.get('ol li').text()).toBe('Keep a copy.');
    expect(first.get('em').text()).toBe('[Drafting note: confirm the date.]');
    expect(document.activeElement).toBe(second.element);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      templateText,
      templateText,
    ]);

    first.element.editor.commands.setContent('<p>Changed first copy.</p>');
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'Changed first copy.',
      templateText,
    ]);
    await insertFirstTemplate();
    expect(terms()).toHaveLength(3);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms[2]).toBe(
      templateText
    );
  });

  it('appends, scrolls and focuses a blank term, and removes only the chosen editor', async () => {
    const scroll = vi.spyOn(Element.prototype, 'scrollIntoView');
    const { wrapper, add, terms, deleteButton } = mountForm();
    await add();
    const first = terms()[0];
    first.element.editor.commands.setContent('<p>First term.</p>');
    await add();
    const second = terms()[1];
    expect(scroll).toHaveBeenLastCalledWith({ block: 'nearest' });
    expect(scroll.mock.contexts.at(-1)).toBe(
      second.element.closest('.term-editor')
    );
    expect(document.activeElement).toBe(second.element);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'First term.',
      '',
    ]);
    expect(wrapper.vm.validate()).toBe(false);

    await deleteButton(2).trigger('click');
    expect(terms()[0].element).toBe(first.element);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'First term.',
    ]);
    expect(wrapper.vm.validate()).toBe(true);
    await deleteButton(1).trigger('click');
    expect(terms()).toHaveLength(0);
    expect(wrapper.vm.validate()).toBe(true);
  });

  it('keeps content and validation with the same editors after reordering', async () => {
    const { wrapper, add, terms, reverseTerms } = mountForm();
    await add();
    await add();
    const [invalid, valid] = terms();
    invalid.element.editor.commands.setContent(
      '<ul><li><p><strong>&nbsp;</strong><em></em></p></li></ul>'
    );
    valid.element.editor.commands.setContent(
      '<p><strong>Jos\u00e9</strong> files a copy.</p><p>Keep the original.</p>'
    );
    expect(wrapper.vm.validate()).toBe(false);
    await nextTick();
    expect(invalid.attributes('aria-invalid')).toBe('true');
    expect(valid.attributes('aria-invalid')).toBe('false');

    await reverseTerms();
    const [reorderedFirst, reorderedSecond] = terms();
    expect(reorderedFirst.element).toBe(valid.element);
    expect(reorderedSecond.element).toBe(invalid.element);
    expect(reorderedFirst.get('strong').text()).toBe('Jos\u00e9');
    expect(reorderedFirst.attributes('aria-invalid')).toBe('false');
    expect(reorderedSecond.attributes('aria-invalid')).toBe('true');
    expect(wrapper.text()).toContain('Enter a term or delete it.');
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'Jos\u00e9 files a copy.\nKeep the original.',
      '',
    ]);

    invalid.element.editor.commands.setContent('<p>Corrected term.</p>');
    await nextTick();
    expect(wrapper.text()).not.toContain('Enter a term or delete it.');
    expect(wrapper.vm.validate()).toBe(true);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms[1]).toBe(
      'Corrected term.'
    );
  });

  it('exposes comments and clerk authorization and starts fresh after remounting', async () => {
    const { wrapper, comments, clerk, editors, add, unmount } = mountForm();
    await add();
    comments.vm.$emit('update:modelValue', 'For the registry.\nSecond line.');
    clerk.vm.$emit('update:modelValue', true);
    editors()[0].element.editor.commands.setContent('<p>Entered reasons.</p>');
    expect(wrapper.vm.getValues()).toMatchObject({
      comments: 'For the registry.\nSecond line.',
      deskOrderDetails: { reasons: 'Entered reasons.', isClerkToSign: true },
    });
    unmount();

    const remounted = mountForm();
    await flushPromises();
    expect(remounted.wrapper.vm.getValues()).toEqual({
      comments: '',
      deskOrderDetails: {
        reasons: '',
        directions: '',
        orderTerms: [],
        isClerkToSign: false,
      },
    });
    expect(remounted.getOrderTermTemplates).toHaveBeenCalledTimes(1);
  });

  it('disables every editing control and prevents collection changes while disabled', async () => {
    const form = mountForm(Promise.resolve([template]));
    await flushPromises();
    await form.insertFirstTemplate();
    await form.add();
    await form.wrapper.setProps({ disabled: true });

    expect(form.comments.props('disabled')).toBe(true);
    expect(form.clerk.props('disabled')).toBe(true);
    expect(form.activator().element.disabled).toBe(true);
    expect(form.addButton().element.disabled).toBe(true);
    expect(form.deleteButton(1).element.disabled).toBe(true);
    expect(form.deleteButton(2).element.disabled).toBe(true);
    expect(form.list.vm.$attrs.disabled).toBe(true);
    expect(form.editors()).toHaveLength(4);
    for (const editor of form.editors()) {
      expect(editor.attributes('contenteditable')).toBe('false');
    }

    await form.add();
    await form.activator().trigger('click');
    await form.activator().trigger('keydown', { key: 'ArrowDown' });
    expect(form.activator().attributes('aria-expanded')).toBe('false');
    await form.deleteButton(1).trigger('click');
    await form.reverseTerms();
    expect(form.wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      templateText,
      '',
    ]);
  });
});
