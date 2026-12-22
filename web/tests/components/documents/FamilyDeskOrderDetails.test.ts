import FamilyDeskOrderDetails from '@/components/documents/FamilyDeskOrderDetails.vue';
import RichTextEditor from '@/components/shared/RichTextEditor.vue';
import type { OrderTermTemplate } from '@/types/OrderTermTemplate';
import type { Editor } from '@tiptap/core';
import { DOMWrapper, flushPromises, mount } from '@vue/test-utils';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { defineComponent, nextTick, ref } from 'vue';
import draggable from 'vuedraggable';
import { components, createVuetify } from 'vuetify/dist/vuetify.js';
import { aliases, mdi } from 'vuetify/iconsets/mdi-svg';

// The Vuetify bundle lets Vitest load the real components without CSS imports.
const {
  VAlert,
  VBtn,
  VCard,
  VCardActions,
  VCardText,
  VCardTitle,
  VDialog,
  VIcon,
  VList,
  VListItem,
  VMenu,
} = components;
const vuetify = createVuetify({
  components: {
    VAlert,
    VBtn,
    VCard,
    VCardActions,
    VCardText,
    VCardTitle,
    VDialog,
    VIcon,
    VList,
    VListItem,
    VMenu,
  },
  icons: { defaultSet: 'mdi', aliases, sets: { mdi } },
  defaults: {
    VDialog: {
      scrollStrategy: 'none',
      transition: false,
    },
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
  templates: Promise<OrderTermTemplate[]> = Promise.resolve([]),
  { nested = false } = {}
) {
  const getOrderTermTemplates = vi.fn(() => templates);
  const options = {
    attachTo: document.body,
    global: {
      provide: { orderService: { getOrderTermTemplates } },
      components: { VCheckbox },
      plugins: [vuetify],
      // The transition stub wraps the scrim and changes Vuetify's click target.
      stubs: { transition: !nested },
    },
  };
  const host = nested
    ? mount(
        defineComponent({
          components: { FamilyDeskOrderDetails },
          setup: () => ({ reviewOpen: ref(true) }),
          template: `
            <v-dialog v-model="reviewOpen" persistent aria-label="Review order">
              <FamilyDeskOrderDetails />
            </v-dialog>
          `,
        }),
        options
      )
    : null;
  const wrapper =
    host?.getComponent(FamilyDeskOrderDetails) ??
    mount(FamilyDeskOrderDetails, options);
  const body = new DOMWrapper(document.body);
  const activator = () =>
    wrapper.get<HTMLButtonElement>('button[aria-haspopup="menu"]');
  const menu = () =>
    body.get(`[id="${activator().attributes('aria-controls')}"] [role="menu"]`);
  const menuItems = () => menu().findAll<HTMLElement>('[role="menuitem"]');
  const clerk = wrapper.getComponent(VCheckbox);
  const list = wrapper.getComponent(draggable);
  const unmount = () => {
    (host ?? wrapper).unmount();
    mountedForms.delete(unmount);
  };
  mountedForms.add(unmount);
  const editor = (label: string) => {
    const field = wrapper
      .findAllComponents(RichTextEditor)
      .find((field) => field.props('label') === label);
    if (!field) throw new Error(`Missing ${label} editor.`);
    return field.get<Editable>('[role="textbox"]');
  };
  const editors = () => wrapper.findAll<Editable>('[role="textbox"]');
  const terms = () => list.findAll<Editable>('[role="textbox"]');
  const addButton = () =>
    wrapper.get<HTMLButtonElement>('[aria-label="Add term"]');
  const deleteButton = (position: number) =>
    list.get<HTMLButtonElement>(`[aria-label="Delete term ${position}"]`);
  const deleteDialog = () =>
    body.find('[role="dialog"].v-overlay--active[aria-labelledby]');
  const deleteDialogButton = (label: 'Cancel' | 'Delete') => {
    const button = deleteDialog()
      .findAll<HTMLButtonElement>('button')
      .find((button) => button.text() === label);
    if (!button) throw new Error(`Missing ${label} button in delete dialog.`);
    return button;
  };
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
    clerk,
    list,
    editor,
    editors,
    terms,
    addButton,
    deleteButton,
    deleteDialog,
    deleteDialogButton,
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
    expect(wrapper.vm.hasContent()).toBe(false);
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

  it.each(['Comments for Registry', 'Reasons', 'Directions', 'Term 1'])(
    'detects meaningful content in %s without validating empty terms',
    async (label) => {
      const { wrapper, editor, add } = mountForm();
      await add();
      await add();

      expect(wrapper.vm.hasContent()).toBe(false);
      const { editor: field } = editor(label).element;
      field.commands.setContent('<p><strong>Draft.</strong></p>');
      expect(wrapper.vm.hasContent()).toBe(true);
      field.commands.clearContent();
      expect(wrapper.vm.hasContent()).toBe(false);
      await nextTick();
      expect(wrapper.text()).not.toContain('Enter a term or delete it.');
    }
  );

  it('ignores whitespace and empty formatting but counts clerk authorization', async () => {
    const { wrapper, editor, clerk, add } = mountForm();
    await add();
    editor('Comments for Registry').element.editor.commands.setContent(
      '<p><em>&nbsp;</em></p>'
    );
    editor('Term 1').element.editor.commands.setContent(
      '<ol><li><p><strong></strong></p></li></ol>'
    );
    expect(wrapper.vm.hasContent()).toBe(false);

    clerk.vm.$emit('update:modelValue', true);
    expect(wrapper.vm.hasContent()).toBe(true);
    clerk.vm.$emit('update:modelValue', false);
    expect(wrapper.vm.hasContent()).toBe(false);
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
    const { wrapper, activator, editor, terms, add } = mountForm(pending);
    await flushPromises();
    editor('Reasons').element.editor.commands.setContent(
      '<p>Before failure.</p>'
    );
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
    editor('Directions').element.editor.commands.setContent(
      '<p>After failure.</p>'
    );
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
    expect(wrapper.vm.hasContent()).toBe(true);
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
    const {
      wrapper,
      add,
      terms,
      deleteButton,
      deleteDialog,
      deleteDialogButton,
    } = mountForm();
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
    expect(deleteDialog().text().replace(/\s+/g, ' ')).toContain(
      'Are you sure you want to delete Term 2? Any changes you have made to this term will be lost.'
    );
    expect(terms()[1].element).toBe(second.element);
    await deleteDialogButton('Delete').trigger('click');
    expect(deleteDialog().exists()).toBe(false);
    expect(terms()[0].element).toBe(first.element);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'First term.',
    ]);
    expect(wrapper.vm.validate()).toBe(true);
    await deleteButton(1).trigger('click');
    expect(terms()).toHaveLength(1);
    await deleteDialogButton('Delete').trigger('click');
    expect(terms()).toHaveLength(0);
    expect(wrapper.vm.validate()).toBe(true);
  });

  it('confirms deletion of a predefined middle term without changing the remaining editors', async () => {
    const form = mountForm(Promise.resolve([template]));
    await flushPromises();
    await form.add();
    await form.insertFirstTemplate();
    await form.add();
    const [first, middle, last] = form.terms();
    first.element.editor.commands.setContent(
      '<p><strong>First</strong> term.</p>'
    );
    expect(form.wrapper.vm.validate()).toBe(false);
    await nextTick();

    await form.deleteButton(2).trigger('click');
    expect(form.deleteDialog().text()).toContain('Delete Term');
    expect(form.terms()).toHaveLength(3);
    expect(form.terms()[0].element).toBe(first.element);
    expect(form.terms()[1].element).toBe(middle.element);
    expect(form.terms()[2].element).toBe(last.element);
    expect(middle.get('strong').text()).toBe('File');
    const confirm = form.deleteDialogButton('Delete');
    expect(confirm.element.type).toBe('button');
    await Promise.all([confirm.trigger('click'), confirm.trigger('click')]);

    expect(form.deleteDialog().exists()).toBe(false);
    expect(form.terms()).toHaveLength(2);
    expect(form.terms()[0].element).toBe(first.element);
    expect(form.terms()[1].element).toBe(last.element);
    expect(first.get('strong').text()).toBe('First');
    expect(last.attributes('aria-invalid')).toBe('true');
    expect(form.wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'First term.',
      '',
    ]);
  });

  it('cancels deletion of an edited predefined term without losing content or validation', async () => {
    const form = mountForm(Promise.resolve([template]));
    await flushPromises();
    await form.insertFirstTemplate();
    await form.add();
    const [edited, blank] = form.terms();
    edited.element.editor.commands.setContent('<p><em>Edited</em> term.</p>');
    expect(form.wrapper.vm.validate()).toBe(false);
    await nextTick();

    await form.deleteButton(1).trigger('click');
    expect(form.deleteDialog().text()).toContain('delete Term 1?');
    const cancel = form.deleteDialogButton('Cancel');
    expect(cancel.element.type).toBe('button');
    await cancel.trigger('click');

    expect(form.deleteDialog().exists()).toBe(false);
    expect(form.terms()[0].element).toBe(edited.element);
    expect(form.terms()[1].element).toBe(blank.element);
    expect(edited.get('em').text()).toBe('Edited');
    expect(blank.attributes('aria-invalid')).toBe('true');
    expect(form.wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'Edited term.',
      '',
    ]);
    await form.deleteButton(2).trigger('click');
    expect(form.deleteDialog().text()).toContain('delete Term 2?');
  });

  it.each(['Escape', 'the scrim'])(
    'dismisses with %s without deleting the term or closing the parent dialog',
    async (dismissal) => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
      const form = mountForm(Promise.resolve([]), { nested: true });
      await form.add();
      const [term] = form.terms();
      term.element.editor.commands.setContent('<p>Keep this term.</p>');

      await form.deleteButton(1).trigger('click');
      await vi.runAllTimersAsync();
      if (dismissal === 'Escape') {
        await form.deleteDialogButton('Cancel').trigger('keydown', {
          key: 'Escape',
        });
      } else {
        const scrim = form.deleteDialog().get('.v-overlay__scrim');
        await scrim.trigger('mousedown');
        await scrim.trigger('click');
      }
      await vi.runAllTimersAsync();

      expect(form.deleteDialog().exists()).toBe(false);
      expect(
        document.querySelector('[aria-label="Review order"].v-overlay--active')
      ).not.toBeNull();
      expect(form.terms()[0].element).toBe(term.element);
      expect(form.wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
        'Keep this term.',
      ]);
    }
  );

  it('keeps content and validation with the same editors after reordering and deletes by identity', async () => {
    const {
      wrapper,
      add,
      terms,
      reverseTerms,
      deleteButton,
      deleteDialog,
      deleteDialogButton,
    } = mountForm();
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

    await deleteButton(2).trigger('click');
    expect(deleteDialog().text()).toContain('delete Term 2?');
    await reverseTerms();
    await deleteButton(2).trigger('click');
    expect(deleteDialog().text()).toContain('delete Term 1?');
    await deleteDialogButton('Delete').trigger('click');
    expect(terms()).toHaveLength(1);
    expect(terms()[0].element).toBe(valid.element);
    expect(wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      'Jos\u00e9 files a copy.\nKeep the original.',
    ]);
  });

  it('dismisses the confirmation if its target no longer exists', async () => {
    const form = mountForm();
    await form.add();
    await form.add();
    const [, remaining] = form.terms();
    await form.deleteButton(1).trigger('click');
    const confirm = form.deleteDialogButton('Delete');

    form.list.vm.$emit(
      'update:modelValue',
      form.list.props('modelValue').slice(1)
    );
    await confirm.trigger('click');

    expect(form.deleteDialog().exists()).toBe(false);
    expect(form.terms()).toHaveLength(1);
    expect(form.terms()[0].element).toBe(remaining.element);
    await form.deleteButton(1).trigger('click');
    expect(form.deleteDialog().text()).toContain('delete Term 1?');
  });

  it('edits formatted registry comments, exposes plain text, and starts fresh after remounting', async () => {
    const { wrapper, editor, clerk, add, deleteButton, unmount } = mountForm();
    await add();
    const comments = editor('Comments for Registry');
    comments.element.editor.commands.setContent(
      '<p><strong>Notify Jos\u00e9.</strong></p><ol><li>Keep a copy.</li></ol>'
    );
    comments.element.focus();
    await nextTick();
    expect(
      wrapper.get(`[id="${comments.attributes('aria-labelledby')}"]`).text()
    ).toBe('Comments for Registry');
    expect(
      wrapper
        .get('[aria-label="Comments for Registry formatting"]')
        .find('button[aria-label="Bold"]')
        .exists()
    ).toBe(true);
    expect(comments.get('strong').text()).toBe('Notify Jos\u00e9.');
    clerk.vm.$emit('update:modelValue', true);
    editor('Reasons').element.editor.commands.setContent(
      '<p>Entered reasons.</p>'
    );
    expect(wrapper.vm.getValues()).toMatchObject({
      comments: 'Notify Jos\u00e9.\n1. Keep a copy.',
      deskOrderDetails: { reasons: 'Entered reasons.', isClerkToSign: true },
    });
    await deleteButton(1).trigger('click');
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
    await remounted.add();
    expect(remounted.deleteDialog().exists()).toBe(false);
  });

  it('disables every editing control and prevents collection changes while disabled', async () => {
    const form = mountForm(Promise.resolve([template]));
    await flushPromises();
    await form.insertFirstTemplate();
    await form.add();
    await form.deleteButton(1).trigger('click');
    const confirm = form.deleteDialogButton('Delete');
    await form.wrapper.setProps({ disabled: true });

    expect(form.editor('Comments for Registry').element.editor.isEditable).toBe(
      false
    );
    expect(form.clerk.props('disabled')).toBe(true);
    expect(form.activator().element.disabled).toBe(true);
    expect(form.addButton().element.disabled).toBe(true);
    expect(form.deleteButton(1).element.disabled).toBe(true);
    expect(form.deleteButton(2).element.disabled).toBe(true);
    expect(form.list.vm.$attrs.disabled).toBe(true);
    for (const editor of form.editors()) {
      expect(editor.attributes('contenteditable')).toBe('false');
    }

    await form.add();
    await form.activator().trigger('click');
    await form.activator().trigger('keydown', { key: 'ArrowDown' });
    expect(form.activator().attributes('aria-expanded')).toBe('false');
    await confirm.trigger('click');
    await form.deleteButton(1).trigger('click');
    expect(form.deleteDialog().exists()).toBe(false);
    await form.reverseTerms();
    expect(form.wrapper.vm.getValues().deskOrderDetails.orderTerms).toEqual([
      templateText,
      '',
    ]);
    await form.wrapper.setProps({ disabled: false });
    expect(form.deleteDialog().exists()).toBe(false);
  });
});
