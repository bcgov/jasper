<template>
  <v-textarea
    v-model="content"
    :label="editing ? 'Edit note' : 'Add a note'"
    auto-grow
    rows="2"
    :variant="editing ? undefined : 'outlined'"
    :hide-details="editing ? false : 'auto'"
    :class="{ 'mb-2': editing }"
    :disabled="disabled"
  />
  <v-combobox
    v-model="tags"
    label="Tags"
    multiple
    chips
    closable-chips
    :class="editing ? 'mb-2' : 'mt-2'"
    :disabled="disabled"
  />

  <div v-if="editing" class="d-flex ga-2 justify-end">
    <v-btn
      size="small"
      variant="tonal"
      :disabled="disabled"
      @click="emit('cancel')"
    >
      Cancel
    </v-btn>
    <v-btn
      size="small"
      color="primary"
      :disabled="saveDisabled || disabled || !content.trim()"
      @click="emit('save')"
    >
      Save
    </v-btn>
  </div>
  <v-btn
    v-else
    block
    color="primary"
    class="mt-2"
    :disabled="saveDisabled || disabled || !content.trim()"
    @click="emit('save')"
  >
    Save Note
  </v-btn>
</template>

<script setup lang="ts">
  const content = defineModel<string>('content', { required: true });
  const tags = defineModel<string[]>('tags', { required: true });
  defineProps<{
    editing?: boolean;
    disabled: boolean;
    saveDisabled?: boolean;
  }>();
  const emit = defineEmits<{
    save: [];
    cancel: [];
  }>();
</script>
