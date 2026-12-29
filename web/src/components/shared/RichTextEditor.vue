<template>
  <div
    class="rich-text"
    :class="{ 'rich-text--disabled': disabled }"
    @focusin="hasFocus = true"
    @focusout="onFocusOut"
  >
    <span :id="labelId" class="d-block text-body-2 mb-1">{{ label }}</span>
    <div
      class="rich-text__field"
      :class="{ 'rich-text__field--invalid': hasErrors }"
    >
      <EditorContent :editor="editor" class="rich-text__content" />
      <div
        v-if="hasFocus && editable"
        role="group"
        :aria-label="`${label} formatting`"
        class="rich-text__toolbar d-flex flex-wrap pa-1"
      >
        <v-btn
          v-for="{ command, label: name, icon, format } in controls"
          :key="command"
          type="button"
          :icon="icon"
          :aria-label="name"
          :aria-pressed="format ? editor?.isActive(format) : undefined"
          :color="format && editor?.isActive(format) ? 'primary' : undefined"
          :disabled="!editor?.can()[command]()"
          variant="text"
          density="compact"
          @mousedown.prevent
          @click="apply(command)"
        />
      </div>
    </div>
    <div v-if="hasErrors" :id="errorId" class="text-caption text-error mt-1">
      <div v-for="(message, index) in messages" :key="index">{{ message }}</div>
    </div>
  </div>
</template>

<script setup lang="ts">
  import {
    isRichTextEmpty,
    prepareRichTextHtml,
    serializeRichText,
  } from '@/utils/richText';
  import {
    mdiFormatBold,
    mdiFormatItalic,
    mdiFormatListBulleted,
    mdiFormatListNumbered,
    mdiRedo,
    mdiUndo,
  } from '@mdi/js';
  import { createDocument } from '@tiptap/core';
  import { Fragment, Slice } from '@tiptap/pm/model';
  import StarterKit from '@tiptap/starter-kit';
  import { EditorContent, useEditor } from '@tiptap/vue-3';
  import { computed, ref, useId, watch } from 'vue';

  const props = defineProps<{
    label: string;
    disabled?: boolean;
    readonly?: boolean;
    errorMessages?: string | readonly string[];
  }>();
  const model = defineModel<string>();
  const id = useId();
  const labelId = `${id}-label`;
  const errorId = `${id}-errors`;
  const hasFocus = ref(false);
  const editable = computed(() => !props.disabled && !props.readonly);
  const messages = computed(() =>
    typeof props.errorMessages === 'string'
      ? [props.errorMessages].filter(Boolean)
      : (props.errorMessages ?? [])
  );
  const hasErrors = computed(() => messages.value.length > 0);

  const controls = [
    {
      command: 'toggleBold',
      label: 'Bold',
      icon: mdiFormatBold,
      format: 'bold',
    },
    {
      command: 'toggleItalic',
      label: 'Italic',
      icon: mdiFormatItalic,
      format: 'italic',
    },
    {
      command: 'toggleOrderedList',
      label: 'Numbered list',
      icon: mdiFormatListNumbered,
      format: 'orderedList',
    },
    {
      command: 'toggleBulletList',
      label: 'Bulleted list',
      icon: mdiFormatListBulleted,
      format: 'bulletList',
    },
    { command: 'undo', label: 'Undo', icon: mdiUndo, format: null },
    { command: 'redo', label: 'Redo', icon: mdiRedo, format: null },
  ] as const;
  type ToolbarCommand = (typeof controls)[number]['command'];

  let synchronizedHtml = model.value ?? '';
  const editor = useEditor({
    content: prepareRichTextHtml(synchronizedHtml),
    editable: editable.value,
    enableInputRules: false,
    enablePasteRules: false,
    extensions: [
      StarterKit.configure({
        blockquote: false,
        code: false,
        codeBlock: false,
        heading: false,
        horizontalRule: false,
        link: false,
        strike: false,
        trailingNode: false,
        underline: false,
      }),
    ],
    editorProps: {
      attributes: () => {
        const attributes: Record<string, string> = {
          'aria-multiline': 'true',
          'aria-labelledby': labelId,
          'aria-invalid': String(hasErrors.value),
          'aria-disabled': String(!!props.disabled),
          'aria-readonly': String(!!props.readonly),
        };
        if (hasErrors.value) attributes['aria-describedby'] = errorId;
        if (!props.disabled) attributes.tabindex = '0';
        return attributes;
      },
      transformPastedHTML: prepareRichTextHtml,
      clipboardTextParser(text, context) {
        // The default parser collapses "First\n\nSecond" to two paragraphs.
        const { schema } = context.doc.type;
        const marks = context.marks();
        const paragraphs = text.split(/\r\n?|\n/).map((line) => {
          return schema.nodes.paragraph.create(
            null,
            line ? schema.text(line, marks) : null
          );
        });
        return Slice.maxOpen(Fragment.fromArray(paragraphs));
      },
    },
    onUpdate: ({ editor }) => {
      synchronizedHtml = editor.getHTML();
      model.value = synchronizedHtml;
    },
  });

  watch([editor, model], ([instance, value]) => {
    const html = value ?? '';
    if (!instance || html === synchronizedHtml) return;

    const doc = createDocument(prepareRichTextHtml(html), instance.schema);
    synchronizedHtml = html;
    if (!doc.eq(instance.state.doc)) {
      instance
        .chain()
        .setContent(doc, { emitUpdate: false })
        .setMeta('addToHistory', false)
        .run();
    }
  });

  watch(
    [editor, () => props.disabled, () => props.readonly, hasErrors],
    ([instance]) => {
      if (!instance) return;
      instance.setEditable(editable.value, false);
      if (!editable.value && !instance.view.hasFocus()) hasFocus.value = false;
    }
  );

  function onFocusOut(event: FocusEvent) {
    const root = event.currentTarget;
    const next = event.relatedTarget;
    hasFocus.value =
      root instanceof HTMLElement &&
      next instanceof Node &&
      root.contains(next);
  }

  function focus() {
    const instance = editor.value;
    if (props.disabled || !instance || instance.isDestroyed) return;

    if (props.readonly) {
      instance.view.dom.focus({ preventScroll: true });
    } else {
      instance.view.focus();
    }
  }

  function apply(command: ToolbarCommand) {
    const instance = editor.value;
    if (
      editable.value &&
      instance &&
      !instance.isDestroyed &&
      instance.can()[command]()
    ) {
      instance.commands[command]();
      focus();
    }
  }

  function getPlainText() {
    const instance = editor.value;
    return instance && !instance.isDestroyed
      ? serializeRichText(instance.state.doc)
      : '';
  }

  function isEmpty() {
    const instance = editor.value;
    return (
      !instance || instance.isDestroyed || isRichTextEmpty(instance.state.doc)
    );
  }

  defineExpose({ focus, getPlainText, isEmpty });
</script>

<style scoped>
  .rich-text__field {
    border: 1px solid rgba(var(--v-border-color), var(--v-border-opacity));
  }

  .rich-text__field:focus-within {
    border-color: rgb(var(--v-theme-primary));
    box-shadow: 0 0 0 1px rgb(var(--v-theme-primary));
  }

  .rich-text__field--invalid,
  .rich-text__field--invalid:focus-within {
    border-color: rgb(var(--v-theme-error));
  }

  .rich-text__field--invalid:focus-within {
    box-shadow: 0 0 0 1px rgb(var(--v-theme-error));
  }

  .rich-text--disabled {
    opacity: var(--v-disabled-opacity);
  }

  .rich-text__content {
    display: grid;
    /* A manual resize can add room without capping natural content growth. */
    min-height: min-content;
    overflow: auto;
    resize: vertical;
  }

  .rich-text--disabled .rich-text__content {
    resize: none;
  }

  .rich-text__toolbar {
    border-top: 1px solid rgba(var(--v-border-color), var(--v-border-opacity));
  }

  .rich-text__field :deep(.tiptap) {
    min-height: 3.5rem;
    padding: 0.25rem 0.375rem;
    outline: none;
    overflow-wrap: anywhere;
  }

  .rich-text__field :deep(.tiptap p) {
    margin: 0;
  }

  .rich-text__field :deep(.tiptap p + p),
  .rich-text__field :deep(.tiptap p + ol),
  .rich-text__field :deep(.tiptap p + ul),
  .rich-text__field :deep(.tiptap ol + p),
  .rich-text__field :deep(.tiptap ul + p) {
    margin-top: 0.35em;
  }

  .rich-text__field :deep(.tiptap ol),
  .rich-text__field :deep(.tiptap ul) {
    padding-inline-start: 1.5em;
    list-style-position: outside;
  }

  .rich-text__field :deep(.tiptap ol) {
    list-style-type: decimal;
  }

  .rich-text__field :deep(.tiptap ul) {
    list-style-type: disc;
  }

  .rich-text__field :deep(.tiptap li) {
    display: list-item;
  }
</style>
