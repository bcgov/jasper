import RichTextEditor from '@/components/shared/RichTextEditor.vue';
import type { Editor } from '@tiptap/core';
import { closeHistory } from '@tiptap/pm/history';
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { h, nextTick, ref } from 'vue';

enableAutoUnmount(afterEach);

const options = () => ({
  attachTo: document.body,
  global: {
    stubs: {
      VBtn: { template: '<button><slot /></button>' },
    },
  },
});

async function mountEditor(props: Partial<InstanceType<typeof RichTextEditor>['$props']> = {}) {
  const wrapper = mount(RichTextEditor, {
    ...options(),
    props: { label: 'Content', ...props },
  });
  await flushPromises();
  const control = wrapper.get<HTMLElement & { editor: Editor }>('[role="textbox"]');
  const button = (name: string) => wrapper.get<HTMLButtonElement>(`button[aria-label="${name}"]`);
  return { wrapper, control, editor: control.element.editor, button };
}

describe('RichTextEditor', () => {
  it('starts empty and does not emit normalized initial HTML', async () => {
    const { wrapper, control } = await mountEditor();
    expect(wrapper.vm.isEmpty()).toBe(true);
    expect(wrapper.vm.getPlainText()).toBe('');
    const label = wrapper.get(`[id="${control.attributes('aria-labelledby')}"]`);
    expect(label.text()).toBe('Content');
    expect(wrapper.emitted('update:modelValue')).toBeUndefined();
  });

  it('preserves the legacy template structure, wording and emphasis', async () => {
    const { wrapper, control } = await mountEditor({
      modelValue:
        '<div><font size=2 color=black>Serve (name 2) with:</font></div>\r\n\r\n' +
        '<div>&nbsp;</div>\r\n\r\n<ol>\r\n  <li><font size=2 color=black>Application (doc #)</font></li>\r\n' +
        '  <li><font size=2><em>&nbsp;</em>Instructions for Filing a Reply</font></li>\r\n</ol>\r\n\r\n' +
        '<div><font size=2><em>N.B. The <strong>applicant</strong> must file ' +
        'Jos\u00e9\u2019s copy.<br>[Optional]</em></font></div>',
    });

    expect(control.get('strong em, em strong').text()).toBe('applicant');
    expect(control.findAll('ol li')).toHaveLength(2);
    expect(control.find('font').exists()).toBe(false);
    expect(wrapper.vm.getPlainText()).toBe(
      'Serve (name 2) with:\n\n1. Application (doc #)\n2. \u00a0Instructions for Filing a Reply' +
      '\nN.B. The applicant must file Jos\u00e9\u2019s copy.\n[Optional]'
    );
    expect(wrapper.emitted('update:modelValue')).toBeUndefined();
  });

  it('keeps ordered, bulleted and mixed hierarchies when indentation is removed', async () => {
    const { wrapper } = await mountEditor({
      modelValue:
        '<ol start="4"><li><p>Disclosure<br>Required</p><p>File with the registry.</p>' +
        '<ol start="3"><li>Returns<ul><li>Attachments</li></ul></li>' +
        '<li>Bank statements</li></ol><ul><li>Proof of service</li></ul></li>' +
        '<li>Parenting arrangements</li></ol><p>Copies:</p>' +
        '<ul><li>Copies<ul><li>Email<ul><li>PDF</li></ul></li></ul>' +
        '<ol start="2"><li>Serve</li></ol></li><li>Keep originals</li></ul>' +
        '<ol><li>Restart</li></ol>',
    });

    expect(wrapper.vm.getPlainText().replace(/^[ \t]+/gm, '')).toBe(
      [
        '4. Disclosure',
        'Required',
        'File with the registry.',
        '4.3. Returns',
        '4.3.* Attachments',
        '4.4. Bank statements',
        '4.* Proof of service',
        '5. Parenting arrangements',
        'Copies:',
        '* Copies',
        '** Email',
        '*** PDF',
        '*.2. Serve',
        '* Keep originals',
        '1. Restart',
      ].join('\n')
    );
  });

  it('does not count empty nested list items as meaningful content', async () => {
    const { wrapper } = await mountEditor({
      modelValue: '<ol start="4"><li><p></p><ul><li><p>&nbsp;</p></li></ul></li></ol>',
    });

    expect(wrapper.vm.isEmpty()).toBe(true);
    expect(wrapper.vm.getPlainText()).toBe('');
  });

  it('keeps preformatted line breaks and nested emphasis on initialization', async () => {
    const { wrapper, control } = await mountEditor({
      modelValue:
        '<p>Before</p><pre>Jos\u00e9 &amp; family\r\n\r\n' +
        '<strong><em>Bring\ncopies</em></strong><br>File the order</pre><p>After</p>',
    });

    expect(wrapper.vm.getPlainText()).toBe(
      'Before\nJos\u00e9 & family\n\nBring\ncopies\nFile the order\nAfter'
    );
    expect(
      control.findAll('strong em, em strong').map((mark) => mark.text()).join('')
    ).toBe('Bringcopies');
    expect(control.find('pre, code').exists()).toBe(false);
  });

  it('publishes edits, preserves selection and undo on echo, and follows external replacements', async () => {
    const { wrapper, editor } = await mountEditor({ modelValue: '<p>First</p>' });
    editor.commands.setTextSelection(6);
    editor.view.dispatch(editor.state.tr.insertText(' edit'));
    expect(wrapper.emitted('update:modelValue')).toEqual([['<p>First edit</p>']]);

    await wrapper.setProps({ modelValue: '<p>First edit</p>' });
    expect(editor.state.selection.from).toBe(11);
    expect(editor.can().undo()).toBe(true);
    await wrapper.setProps({ modelValue: '<div><font>Updated</font></div>' });
    expect(wrapper.vm.getPlainText()).toBe('Updated');
    await wrapper.setProps({ modelValue: '<p><em>Updated again</em></p>' });
    expect(wrapper.vm.getPlainText()).toBe('Updated again');
    await wrapper.setProps({ modelValue: '' });
    expect(wrapper.vm.isEmpty()).toBe(true);
    expect(wrapper.emitted('update:modelValue')).toHaveLength(1);
  });

  it('pastes supported Word formatting and removes active content and unsupported styles', async () => {
    const { wrapper, control, editor } = await mountEditor({
      modelValue: '<p onclick="alert(1)">Initial<script>unwanted</script></p>',
    });
    expect(wrapper.vm.getPlainText()).toBe('Initial');
    expect(control.find('[onclick], script').exists()).toBe(false);
    editor.commands.selectAll();
    editor.view.pasteHTML(
      '<h2>[Heading text]</h2><p class="MsoNormal" onclick="alert(1)">' +
      '<span style="font-weight: 700; font-style: italic; color: red">Office text' +
      '<strong style="font-weight: 400; font-style: normal">' +
      '<a href="javascript:alert(1)"><u> kept</u></a></strong></span>' +
      '<script>unwanted</script><img src="https://example.invalid/image" onerror="alert(1)">' +
      '<br></p><ol start="3" type="a"><li>File the copy</li></ol>'
    );

    expect(wrapper.vm.getPlainText()).toBe('[Heading text]\nOffice text kept\n\n3. File the copy');
    expect(control.get('strong em, em strong').text()).toBe('Office text');
    expect(control.find('h2, a, u, script, img, [onclick], [onerror], [style], ol[type]').exists())
      .toBe(false);
    expect(control.get('ol').attributes('start')).toBe('3');
  });

  it('pastes explicit preformatted lines without retaining active content or CSS', async () => {
    const { wrapper, control, editor } = await mountEditor({
      modelValue: '<p>Replace me</p>',
    });
    editor.commands.selectAll();
    editor.view.pasteHTML(
      '<p>Before</p><pre onclick="ignored()">File<br>Serve\n' +
      '<script>discarded\ntext</script>Wait</pre>' +
      '<p><span style="white-space: pre-wrap; color: red">Signed\r\n\r\n' +
      '<em>Seal\nDelivered</em></span></p>' +
      '<p>After</p>'
    );

    expect(wrapper.vm.getPlainText()).toBe(
      'Before\nFile\nServe\nWait\nSigned\n\nSeal\nDelivered\nAfter'
    );
    expect(control.find('pre, code, script, [onclick], [style]').exists()).toBe(false);
  });

  it('keeps pasted table cells separate without importing table formatting', async () => {
    const { wrapper, control, editor } = await mountEditor();
    editor.view.pasteHTML(
      '<table><tbody><tr><th>Document</th><th>Due</th></tr>' +
      '<tr><td><p>File order</p></td><td>Monday</td></tr></tbody></table>'
    );

    expect(wrapper.vm.getPlainText()).toBe('Document\nDue\nFile order\nMonday');
    expect(control.find('table, td, th').exists()).toBe(false);
  });

  it('ignores malformed pasted list starts instead of importing partial numbers', async () => {
    const { wrapper, control, editor } = await mountEditor();
    editor.view.pasteHTML('<ol start="3rd"><li>Serve</li></ol><ol start=""><li>File</li></ol>');

    expect(wrapper.vm.getPlainText()).toBe('1. Serve\n1. File');
    expect(control.find('ol[start]').exists()).toBe(false);
  });

  it('preserves multiline plain paste and literal drafting punctuation', async () => {
    const { wrapper, editor } = await mountEditor();
    editor.view.pasteText('Jos\u00e9\r\n\r\n**literal** -- (name)\r[draft]');
    expect(wrapper.vm.getPlainText()).toBe('Jos\u00e9\n\n**literal** -- (name)\n[draft]');
    expect(editor.state.doc.childCount).toBe(4);
  });

  it('inserts a hard break on Shift+Enter and a new paragraph on Enter', async () => {
    const { wrapper, control, editor } = await mountEditor({ modelValue: '<p>Term</p>' });
    editor.commands.setTextSelection(5);
    wrapper.vm.focus();
    await control.trigger('keydown', { key: 'Enter', shiftKey: true });
    editor.view.dispatch(editor.state.tr.insertText('continued'));
    await control.trigger('keydown', { key: 'Enter' });
    editor.view.dispatch(editor.state.tr.insertText('Next paragraph'));

    expect(control.findAll('p')).toHaveLength(2);
    expect(control.get('p').find('br').exists()).toBe(true);
    expect(wrapper.vm.getPlainText()).toBe('Term\ncontinued\nNext paragraph');
  });

  it('keeps focus and selection through formatting, and exposes working list and history controls', async () => {
    const { wrapper, editor, control, button } = await mountEditor({ modelValue: '<p>Order</p>' });
    expect(wrapper.find('[role="group"]').exists()).toBe(false);
    wrapper.vm.focus();
    await nextTick();
    expect(document.activeElement).toBe(control.element);
    expect(button('Undo').element.disabled).toBe(true);
    editor.commands.setTextSelection({ from: 1, to: 6 });

    button('Bold').element.focus();
    await nextTick();
    expect(wrapper.find('[role="group"]').exists()).toBe(true);
    expect(button('Bold').attributes('type')).toBe('button');
    await button('Bold').trigger('click');
    await button('Italic').trigger('click');
    expect(control.get('strong em, em strong').text()).toBe('Order');
    expect(editor.state.selection.from).toBe(1);
    expect(editor.state.selection.to).toBe(6);
    await vi.waitFor(() => expect(button('Bold').attributes('aria-pressed')).toBe('true'));

    await button('Numbered list').trigger('click');
    expect(wrapper.vm.getPlainText()).toBe('1. Order');
    editor.view.dispatch(closeHistory(editor.state.tr));
    await button('Bulleted list').trigger('click');
    expect(wrapper.vm.getPlainText()).toBe('* Order');
    await vi.waitFor(() => expect(button('Undo').element.disabled).toBe(false));
    await button('Undo').trigger('click');
    expect(wrapper.vm.getPlainText()).toBe('1. Order');
    await vi.waitFor(() => expect(button('Redo').element.disabled).toBe(false));
    await button('Redo').trigger('click');
    expect(wrapper.vm.getPlainText()).toBe('* Order');

    const outside = document.createElement('button');
    document.body.append(outside);
    try {
      outside.focus();
      await nextTick();
      expect(wrapper.find('[role="group"]').exists()).toBe(false);
    } finally {
      outside.remove();
    }
  });

  it('updates validation and editability without rebuilding the document', async () => {
    const { wrapper, editor, control } = await mountEditor({ modelValue: '<p>Order</p>' });
    const doc = editor.state.doc;
    const clipboardData = new DataTransfer();
    clipboardData.setData('text/plain', ' added');
    const paste = () => control.element.dispatchEvent(new ClipboardEvent('paste', {
      bubbles: true,
      cancelable: true,
      clipboardData,
    }));

    await wrapper.setProps({ disabled: true, errorMessages: ['Check this content'] });
    expect(editor.isEditable).toBe(false);
    expect(control.attributes('contenteditable')).toBe('false');
    expect(control.attributes('tabindex')).toBeUndefined();
    expect(control.attributes('aria-invalid')).toBe('true');
    expect(wrapper.get(`[id="${control.attributes('aria-describedby')}"]`).text()).toBe('Check this content');
    wrapper.vm.focus();
    expect(document.activeElement).not.toBe(control.element);
    expect(wrapper.find('[role="group"]').exists()).toBe(false);
    paste();
    expect(editor.state.doc).toBe(doc);

    await wrapper.setProps({ disabled: false, readonly: true });
    wrapper.vm.focus();
    await nextTick();
    expect(document.activeElement).toBe(control.element);
    expect(control.attributes('aria-readonly')).toBe('true');
    expect(editor.isEditable).toBe(false);
    expect(wrapper.find('[role="group"]').exists()).toBe(false);
    paste();
    expect(editor.state.doc).toBe(doc);

    await wrapper.setProps({ readonly: false, errorMessages: [] });
    expect(editor.isEditable).toBe(true);
    expect(editor.state.doc).toBe(doc);
    expect(wrapper.emitted('update:modelValue')).toBeUndefined();
    editor.commands.setTextSelection(6);
    paste();
    expect(wrapper.vm.getPlainText()).toBe('Order added');
  });

  it('keeps instances independent and releases a removed editor before remounting', async () => {
    const showFirst = ref(true);
    const host = mount({
      setup: () => () => h('div', [
        showFirst.value ? h(RichTextEditor, { key: 'first', label: 'First' }) : null,
        h(RichTextEditor, { key: 'second', label: 'Second', modelValue: '<p>Second</p>' }),
      ]),
    }, options());
    await flushPromises();
    const [first, second] = host.findAllComponents(RichTextEditor);
    const firstControl = first.get<HTMLElement & { editor: Editor }>('[role="textbox"]');
    const secondControl = second.get('[role="textbox"]');
    expect(firstControl.attributes('aria-labelledby')).not.toBe(secondControl.attributes('aria-labelledby'));
    const editor = firstControl.element.editor;
    editor.view.dispatch(editor.state.tr.insertText('First edit'));
    first.vm.focus();
    await nextTick();
    expect(first.find('[role="group"]').exists()).toBe(true);
    expect(second.find('[role="group"]').exists()).toBe(false);
    expect(second.vm.getPlainText()).toBe('Second');
    expect(second.emitted('update:modelValue')).toBeUndefined();

    showFirst.value = false;
    await nextTick();
    expect(editor.isDestroyed).toBe(true);
    expect(second.vm.getPlainText()).toBe('Second');

    showFirst.value = true;
    await flushPromises();
    expect(host.findAllComponents(RichTextEditor)[0].vm.isEmpty()).toBe(true);
  });
});
