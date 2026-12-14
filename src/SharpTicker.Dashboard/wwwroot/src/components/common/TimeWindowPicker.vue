<script setup lang="ts">
// Picks the planned-time window of a run list: a ready range, or a custom start and end. The control keeps one size:
// the custom times are typed in a small menu under it, so choosing them never moves the toolbar around it.
import { computed, ref } from 'vue'
import { TIME_WINDOWS, localToIso, shortWindowText, type TimeWindow, type TimeWindowKey } from '@/utilities/timeWindow'

const props = defineProps<{ modelValue: TimeWindow }>()
const emit = defineEmits<{ (e: 'update:modelValue', value: TimeWindow): void }>()

const customOpen = ref(false)
const draftFrom = ref('')
const draftTo = ref('')

const openCustom = () => {
  draftFrom.value = props.modelValue.key === 'custom' ? (props.modelValue.from ?? '') : ''
  draftTo.value = props.modelValue.key === 'custom' ? (props.modelValue.to ?? '') : ''
  customOpen.value = true
}

// A ready range applies at once; Custom range first asks for the times and applies nothing until Apply.
const setKey = (key: TimeWindowKey) => (key === 'custom' ? openCustom() : emit('update:modelValue', { key }))

const draftError = computed(() => {
  const from = localToIso(draftFrom.value)
  const to = localToIso(draftTo.value)
  if (!from && !to) return 'Set a start, an end or both.'
  if (from && to && from >= to) return 'The start must be before the end.'
  return ''
})

const apply = () => {
  if (draftError.value) return
  emit('update:modelValue', { key: 'custom', from: draftFrom.value || undefined, to: draftTo.value || undefined })
  customOpen.value = false
}

const selectionText = computed(() =>
  props.modelValue.key === 'custom'
    ? shortWindowText(props.modelValue)
    : (TIME_WINDOWS.find((w) => w.key === props.modelValue.key)?.title ?? ''),
)
</script>

<template>
  <div class="time-window">
    <v-select
      :model-value="modelValue.key"
      :items="TIME_WINDOWS"
      item-title="title"
      item-value="key"
      label="Planned time"
      prepend-inner-icon="mdi-calendar-range"
      variant="outlined"
      density="compact"
      hide-details
      class="window-select"
      :title="selectionText"
      @update:model-value="setKey"
    >
      <template #selection>
        <span class="window-text">{{ selectionText }}</span>
      </template>
      <template v-if="modelValue.key === 'custom'" #append-inner>
        <v-icon size="18" aria-label="Change the custom range" role="button" @click.stop="openCustom">mdi-pencil</v-icon>
      </template>
    </v-select>

    <v-menu
      v-model="customOpen"
      activator="parent"
      :open-on-click="false"
      location="bottom end"
      :close-on-content-click="false"
    >
      <v-card class="custom-card" min-width="300">
        <v-card-text>
          <p class="custom-title">Custom planned time</p>
          <label class="window-side">
            <span>From</span>
            <input v-model="draftFrom" type="datetime-local" @keydown.enter="apply" />
          </label>
          <label class="window-side">
            <span>To</span>
            <input v-model="draftTo" type="datetime-local" @keydown.enter="apply" />
          </label>
          <p class="custom-hint" :class="{ error: draftError }">
            {{ draftError || 'Leave one side empty for an open range.' }}
          </p>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn size="small" variant="text" @click="customOpen = false">Cancel</v-btn>
          <v-btn size="small" variant="tonal" color="primary" :disabled="!!draftError" @click="apply">Apply</v-btn>
        </v-card-actions>
      </v-card>
    </v-menu>
  </div>
</template>

<style scoped>
.time-window {
  position: relative;
  flex: 0 0 auto;
}
.window-select {
  width: 220px;
}
.window-text {
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}
.custom-card {
  background: #2a2a2a;
}
.custom-title {
  margin: 0 0 12px;
  font-weight: 600;
  color: #e0e0e0;
}
.window-side {
  display: grid;
  grid-template-columns: 44px 1fr;
  align-items: center;
  gap: 8px;
  margin-bottom: 10px;
  font-size: 0.85rem;
  color: #bdbdbd;
}
.window-side input {
  color-scheme: dark;
  padding: 6px 8px;
  border: 1px solid rgba(255, 255, 255, 0.24);
  border-radius: 4px;
  background: transparent;
  color: #e0e0e0;
  font: inherit;
}
.window-side input:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 1px;
}
.custom-hint {
  margin: 4px 0 0;
  font-size: 0.78rem;
  color: #9e9e9e;
}
.custom-hint.error {
  color: #ef9a9a;
}
</style>
