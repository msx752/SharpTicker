<script setup lang="ts">
// A status as a small tinted label with its icon, so it reads at a glance and not by colour alone.
import { computed } from 'vue'
import { statusLook } from '@/utilities/statusStyle'

const props = defineProps<{ status: number | string | null | undefined }>()
const look = computed(() => statusLook(props.status))
</script>

<template>
  <span
    v-if="look"
    class="status-badge"
    :style="{ color: look.color, backgroundColor: `${look.color}22`, borderColor: `${look.color}55` }"
  >
    <v-icon size="13" :color="look.color" aria-hidden="true">{{ look.icon }}</v-icon>
    {{ look.word }}
  </span>
  <span v-else class="status-badge unknown">{{ status ?? '—' }}</span>
</template>

<style scoped>
.status-badge {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 1px 8px 1px 6px;
  border: 1px solid;
  border-radius: 999px;
  font-size: 0.75rem;
  font-weight: 600;
  line-height: 1.5;
  white-space: nowrap;
}
.status-badge.unknown {
  color: #bdbdbd;
  border-color: rgba(255, 255, 255, 0.2);
}
</style>
