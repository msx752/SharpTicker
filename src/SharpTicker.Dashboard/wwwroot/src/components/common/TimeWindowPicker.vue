<script setup lang="ts">
// Picks the planned-time window of a run list: a ready range, or a custom start and end. It emits every change.
import { TIME_WINDOWS, type TimeWindow, type TimeWindowKey } from '@/utilities/timeWindow'

const props = defineProps<{ modelValue: TimeWindow }>()
const emit = defineEmits<{ (e: 'update:modelValue', value: TimeWindow): void }>()

const setKey = (key: TimeWindowKey) => emit('update:modelValue', key === 'custom' ? { ...props.modelValue, key } : { key })
const setSide = (side: 'from' | 'to', value: string) => emit('update:modelValue', { ...props.modelValue, [side]: value || undefined })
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
      @update:model-value="setKey"
    />
    <template v-if="modelValue.key === 'custom'">
      <label class="window-side">
        <span>From</span>
        <input type="datetime-local" :value="modelValue.from ?? ''" @change="setSide('from', ($event.target as HTMLInputElement).value)" />
      </label>
      <label class="window-side">
        <span>To</span>
        <input type="datetime-local" :value="modelValue.to ?? ''" @change="setSide('to', ($event.target as HTMLInputElement).value)" />
      </label>
    </template>
  </div>
</template>

<style scoped>
.time-window {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.window-select {
  width: 190px;
  flex: 0 0 auto;
}
.window-side {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: 0.8rem;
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
  font-size: 0.85rem;
}
.window-side input:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 1px;
}
</style>
