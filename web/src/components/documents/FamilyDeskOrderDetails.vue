<template>
  <div class="d-flex flex-column ga-4">
    <v-textarea
      v-model="comments"
      label="Comments for Registry"
      rows="4"
      auto-grow
      clearable
      variant="outlined"
      hide-details
      :disabled="disabled"
    />

    <h2 class="text-h6">Enter Desk Order Details</h2>
    <RichTextEditor
      ref="reasonsEditor"
      v-model="reasons"
      label="Reasons"
      :disabled="disabled"
    />
    <RichTextEditor
      ref="directionsEditor"
      v-model="directions"
      label="Directions"
      :disabled="disabled"
    />

    <div>
      <v-menu :disabled="templateMenuDisabled" location="bottom start">
        <template #activator="{ props: activatorProps }">
          <v-btn
            v-bind="activatorProps"
            class="justify-space-between text-none"
            type="button"
            variant="outlined"
            block
            rounded
            height="48"
            append-icon="$dropdown"
            :loading="templatesLoading"
            :disabled="templateMenuDisabled"
          >
            Insert a term
          </v-btn>
        </template>
        <v-list role="menu" aria-label="Insert a term">
          <v-list-item
            v-if="!templates.length"
            role="menuitem"
            aria-disabled="true"
            title="No predefined terms available"
          />
          <v-list-item
            v-for="template in templates"
            :key="template.id"
            role="menuitem"
            :title="templateTitle(template)"
            @click="insertTemplate(template)"
          />
        </v-list>
      </v-menu>
      <v-alert
        v-if="templatesFailed"
        class="mt-2"
        type="error"
        variant="tonal"
        density="comfortable"
      >
        Predefined terms could not be loaded. You can still add terms manually.
      </v-alert>
    </div>

    <div>
      <div class="d-flex align-center ga-2">
        <h3 class="text-subtitle-1">Terms of Order</h3>
        <v-btn
          type="button"
          :icon="mdiPlus"
          aria-label="Add term"
          variant="text"
          density="comfortable"
          :disabled="disabled"
          @click="addTerm()"
        />
      </div>
      <draggable
        class="d-flex flex-column ga-3"
        :model-value="terms"
        item-key="id"
        handle=".term-drag-handle"
        :disabled="disabled"
        @update:model-value="reorderTerms"
      >
        <template #item="{ element, index }">
          <div class="d-flex align-start ga-2">
            <RichTextEditor
              :ref="(editor) => setTermEditor(element.id, editor)"
              class="term-editor flex-grow-1"
              :model-value="element.html"
              :label="`Term ${index + 1}`"
              :disabled="disabled"
              :error-messages="
                element.invalid ? 'Enter a term or delete it.' : undefined
              "
              @update:model-value="updateTerm(element, $event)"
            />
            <v-icon
              class="term-drag-handle mt-6"
              :class="{ 'term-drag-handle--enabled': !disabled }"
              :icon="mdiDragVertical"
              aria-hidden="true"
            />
            <v-btn
              class="mt-4"
              type="button"
              :icon="mdiDeleteOutline"
              :aria-label="`Delete term ${index + 1}`"
              variant="text"
              density="comfortable"
              :disabled="disabled"
              @click="removeTerm(element.id)"
            />
          </div>
        </template>
      </draggable>
    </div>

    <v-checkbox
      v-model="isClerkToSign"
      label="Pursuant to Provincial Court Family Rule 169, I hereby designate the Clerk of the Court to sign the Order on my behalf."
      hide-details
      :disabled="disabled"
    />
  </div>
</template>

<script setup lang="ts">
  import RichTextEditor from '@/components/shared/RichTextEditor.vue';
  import type { OrderService } from '@/services/OrderService';
  import type { OrderTermTemplate } from '@/types/OrderTermTemplate';
  import { mdiDeleteOutline, mdiDragVertical, mdiPlus } from '@mdi/js';
  import {
    type ComponentPublicInstance,
    computed,
    inject,
    nextTick,
    onMounted,
    ref,
    shallowRef,
    useTemplateRef,
  } from 'vue';
  import draggable from 'vuedraggable';

  interface TermEntry {
    id: number;
    html: string;
    invalid: boolean;
  }

  const props = defineProps<{ disabled?: boolean }>();
  const orderService = inject<OrderService>('orderService');
  const comments = ref('');
  const reasons = ref('');
  const directions = ref('');
  const isClerkToSign = ref(false);
  const terms = ref<TermEntry[]>([]);
  const templates = shallowRef<OrderTermTemplate[]>([]);
  const templatesLoading = ref(true);
  const templatesFailed = ref(false);
  const templateMenuDisabled = computed(
    () => props.disabled || templatesLoading.value || templatesFailed.value
  );

  type Editor = InstanceType<typeof RichTextEditor>;
  const reasonsEditor = useTemplateRef<Editor>('reasonsEditor');
  const directionsEditor = useTemplateRef<Editor>('directionsEditor');
  const termEditors = new Map<number, Editor>();
  let nextTermId = 0;
  let validationRequested = false;

  onMounted(async () => {
    try {
      if (!orderService) throw new Error('Order service was not provided.');
      templates.value = await orderService.getOrderTermTemplates();
    } catch (error) {
      console.error('Failed to load predefined order terms', error);
      templatesFailed.value = true;
    } finally {
      templatesLoading.value = false;
    }
  });

  function templateTitle(template: OrderTermTemplate) {
    return `${template.termCode} \u2014 ${template.termTitle}`;
  }

  function insertTemplate(template: OrderTermTemplate) {
    if (!templateMenuDisabled.value) void addTerm(template.termText);
  }

  async function addTerm(html = '') {
    if (props.disabled) return;

    const id = ++nextTermId;
    terms.value.push({ id, html, invalid: false });
    await nextTick();
    // Tiptap's EditorContent attaches its editable DOM on the next tick.
    await nextTick();
    const editor = termEditors.get(id);
    if (!editor || props.disabled) return;

    const root: unknown = editor.$el;
    if (root instanceof HTMLElement) root.scrollIntoView({ block: 'nearest' });
    editor.focus();
  }

  function setTermEditor(
    id: number,
    editor: Element | ComponentPublicInstance | null
  ) {
    if (editor) termEditors.set(id, editor as Editor);
    else termEditors.delete(id);
  }

  function updateTerm(term: TermEntry, html: string | undefined) {
    if (props.disabled) return;

    term.html = html ?? '';
    if (validationRequested) {
      term.invalid = termEditors.get(term.id)?.isEmpty() ?? true;
    }
  }

  function removeTerm(id: number) {
    if (!props.disabled) {
      terms.value = terms.value.filter((term) => term.id !== id);
    }
  }

  function reorderTerms(reordered: TermEntry[]) {
    if (!props.disabled) terms.value = reordered;
  }

  function validate(): boolean {
    validationRequested = true;
    for (const term of terms.value) {
      term.invalid = termEditors.get(term.id)?.isEmpty() ?? true;
    }
    return terms.value.every((term) => !term.invalid);
  }

  function readText(editor: Editor | null | undefined): string {
    if (!editor) throw new Error('Desk order editor is not mounted.');
    return editor.getPlainText();
  }

  function getValues() {
    return {
      comments: comments.value,
      deskOrderDetails: {
        reasons: readText(reasonsEditor.value),
        directions: readText(directionsEditor.value),
        orderTerms: terms.value.map(({ id }) => readText(termEditors.get(id))),
        isClerkToSign: isClerkToSign.value,
      },
    };
  }

  defineExpose({ validate, getValues });
</script>

<style scoped>
  .term-editor {
    min-width: 0;
  }

  .term-drag-handle--enabled {
    cursor: grab;
  }
</style>
