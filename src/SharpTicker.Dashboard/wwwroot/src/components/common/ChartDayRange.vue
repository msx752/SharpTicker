<script setup lang="ts">
/**
 * How many days a status chart reaches back and ahead of today. The same choice of buttons as the home page timeline,
 * so the charts are set the same way everywhere.
 */
import { computed } from 'vue'

const days = defineModel<number>({ required: true })

const RANGES = [
  { days: 3, label: '3 days' },
  { days: 7, label: 'Week' },
  { days: 30, label: 'Month' },
]

const text = computed(() => `Runs per day, ${days.value} days back and ${days.value} days ahead.`)
</script>

<template>
  <div class="chart-day-range">
    <span class="chart-day-range-text">{{ text }}</span>
    <v-btn-toggle
      v-model="days"
      mandatory
      density="compact"
      variant="outlined"
      divided
      class="chart-day-range-toggle"
      aria-label="How many days the chart reaches back and ahead"
    >
      <v-btn v-for="r in RANGES" :key="r.days" :value="r.days" size="small">{{ r.label }}</v-btn>
    </v-btn-toggle>
  </div>
</template>

<style scoped>
.chart-day-range {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 8px 16px;
  margin-bottom: 12px;
}

.chart-day-range-text {
  color: #b0b0b0;
  font-size: 0.875rem;
}

@media (max-width: 600px) {
  .chart-day-range-toggle {
    width: 100%;
  }

  .chart-day-range-toggle :deep(.v-btn) {
    flex: 1 1 0;
    min-width: 0;
  }
}
</style>
