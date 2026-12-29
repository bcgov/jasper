<template>
  <div class="d-flex flex-column ga-4">
    <RichTextEditor
      ref="commentsEditor"
      v-model="comments"
      label="Comments for Registry"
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
            <div class="d-flex align-center ga-2 mt-4">
              <v-icon
                class="term-drag-handle"
                :class="{ 'term-drag-handle--enabled': !disabled }"
                :icon="mdiDragVertical"
                size="24"
                aria-hidden="true"
              />
              <v-btn
                type="button"
                icon
                :aria-label="`Delete term ${index + 1}`"
                aria-haspopup="dialog"
                variant="text"
                density="comfortable"
                :disabled="disabled"
                @click="requestTermDeletion(element.id, $event)"
              >
                <v-icon :icon="mdiDeleteOutline" size="24" />
              </v-btn>
            </div>
          </div>
        </template>
      </draggable>
    </div>

    <v-dialog
      :model-value="pendingDeleteTermNumber > 0 && !disabled"
      :aria-labelledby="`${deleteTermDialogId}-title`"
      :aria-describedby="`${deleteTermDialogId}-message`"
      width="auto"
      @update:model-value="!$event && closeDeleteTermDialog()"
      @after-enter="focusDeleteCancelButton"
    >
      <v-card max-width="400" class="p-3">
        <v-card-title :id="`${deleteTermDialogId}-title`">
          Delete Term
        </v-card-title>
        <v-card-text :id="`${deleteTermDialogId}-message`">
          Are you sure you want to delete Term {{ pendingDeleteTermNumber }}?
          Any changes you have made to this term will be lost.
        </v-card-text>
        <v-card-actions>
          <v-btn
            ref="deleteCancelButton"
            type="button"
            variant="outlined"
            @click="closeDeleteTermDialog"
          >
            Cancel
          </v-btn>
          <v-btn
            type="button"
            color="error"
            variant="text"
            :disabled="disabled || pendingDeleteTermNumber === 0"
            @click="confirmTermDeletion"
          >
            Delete
          </v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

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
    useId,
    useTemplateRef,
    watch,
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
  const pendingDeleteTermId = ref<number | null>(null);
  const pendingDeleteTermNumber = computed(
    () =>
      terms.value.findIndex(({ id }) => id === pendingDeleteTermId.value) + 1
  );
  const deleteTermDialogId = useId();
  const deleteCancelButton =
    useTemplateRef<ComponentPublicInstance>('deleteCancelButton');
  const templates = shallowRef<OrderTermTemplate[]>([]);
  const templatesLoading = ref(true);
  const templatesFailed = ref(false);
  const templateMenuDisabled = computed(
    () => props.disabled || templatesLoading.value || templatesFailed.value
  );

  type Editor = InstanceType<typeof RichTextEditor>;
  const commentsEditor = useTemplateRef<Editor>('commentsEditor');
  const reasonsEditor = useTemplateRef<Editor>('reasonsEditor');
  const directionsEditor = useTemplateRef<Editor>('directionsEditor');
  const termEditors = new Map<number, Editor>();
  let nextTermId = 0;
  let validationRequested = false;
  let deleteTermTrigger: HTMLButtonElement | null = null;

  watch(
    [() => props.disabled, pendingDeleteTermNumber],
    ([disabled, termNumber]) => {
      if (disabled || termNumber === 0) closeDeleteTermDialog();
    }
  );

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

  function requestTermDeletion(id: number, event: MouseEvent) {
    if (props.disabled || pendingDeleteTermId.value !== null) return;
    if (terms.value.some((term) => term.id === id)) {
      if (event.currentTarget instanceof HTMLButtonElement) {
        deleteTermTrigger = event.currentTarget;
      }
      pendingDeleteTermId.value = id;
    }
  }

  function closeDeleteTermDialog() {
    const trigger = deleteTermTrigger;
    deleteTermTrigger = null;
    pendingDeleteTermId.value = null;
    if (trigger) {
      void nextTick(() => {
        if (
          pendingDeleteTermId.value === null &&
          trigger.isConnected &&
          !trigger.disabled
        ) {
          trigger.focus({ preventScroll: true });
        }
      });
    }
  }

  function focusDeleteCancelButton() {
    const button: unknown = deleteCancelButton.value?.$el;
    if (button instanceof HTMLButtonElement) {
      button.focus({ preventScroll: true });
    }
  }

  function confirmTermDeletion() {
    const id = pendingDeleteTermId.value;
    const hasTarget = pendingDeleteTermNumber.value > 0;
    closeDeleteTermDialog();
    if (id !== null && hasTarget) removeTerm(id);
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

  function hasContent(): boolean {
    return (
      isClerkToSign.value ||
      [commentsEditor.value, reasonsEditor.value, directionsEditor.value].some(
        (editor) => editor?.isEmpty() === false
      ) ||
      terms.value.some(({ id }) => termEditors.get(id)?.isEmpty() === false)
    );
  }

  function readText(editor: Editor | null | undefined): string {
    if (!editor) throw new Error('Desk order editor is not mounted.');
    return editor.getPlainText();
  }

  function getValues() {
    return {
      comments: readText(commentsEditor.value),
      deskOrderDetails: {
        reasons: readText(reasonsEditor.value),
        directions: readText(directionsEditor.value),
        orderTerms: terms.value.map(({ id }) => readText(termEditors.get(id))),
        isClerkToSign: isClerkToSign.value,
      },
    };
  }

  defineExpose({ validate, getValues, hasContent });
</script>

<style scoped>
  .term-editor {
    min-width: 0;
  }

  .term-drag-handle--enabled {
    cursor: grab;
  }
</style>
