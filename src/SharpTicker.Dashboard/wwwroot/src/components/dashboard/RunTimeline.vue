<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { formatDate } from '@/utilities/dateTimeParser'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { LANES, rangeText, tickText, timelineMarks, type Mark, type Run, type StatusName } from '@/utilities/overview'

const props = defineProps<{
  runs: Run[]
  now: number
  hours: number
  timeZone?: string
  loading?: boolean
  /** What the runs were read from, shown under the timeline. */
  note?: string
}>()

const router = useRouter()

// The colours of the status chips on the other pages.
const COLORS: Record<StatusName, string> = {
  Idle: '#9e9e9e',
  Queued: '#26c6da',
  InProgress: '#64b5f6',
  Done: '#66bb6a',
  DueDone: '#2e7d32',
  Failed: '#ef5350',
  Cancelled: '#ffb74d',
  Skipped: '#ba68c8',
}
const ICONS: Record<StatusName, string> = {
  Idle: 'mdi-clock-outline',
  Queued: 'mdi-timer-sand',
  InProgress: 'mdi-progress-clock',
  Done: 'mdi-check-circle',
  DueDone: 'mdi-check-circle-outline',
  Failed: 'mdi-close-circle',
  Cancelled: 'mdi-cancel',
  Skipped: 'mdi-debug-step-over',
}
const LEGEND: { status: StatusName; text: string }[] = [
  { status: 'Failed', text: 'Failed' },
  { status: 'Cancelled', text: 'Cancelled' },
  { status: 'InProgress', text: 'Running' },
  { status: 'Skipped', text: 'Skipped' },
  { status: 'Done', text: 'Done' },
  { status: 'Idle', text: 'Planned' },
]

// A mark is about 30 px wide with its count: marks of one lane are kept that far apart at the rail's real width
const MARK_PX = 30
const railEl = ref<HTMLElement | null>(null)
const railWidth = ref(0)
let railObserver: ResizeObserver | undefined
onMounted(() => {
  if (typeof ResizeObserver === 'undefined') return
  railObserver = new ResizeObserver(([entry]) => (railWidth.value = entry.contentRect.width))
  watch(railEl, (el, old) => {
    if (old) railObserver?.unobserve(old)
    if (el) railObserver?.observe(el)
  }, { immediate: true })
})
onBeforeUnmount(() => railObserver?.disconnect())
const markGap = computed(() => (railWidth.value > 0 ? Math.max(1.5, (MARK_PX / railWidth.value) * 100) : 1.5))
const marks = computed(() => timelineMarks(props.runs, props.now, props.hours, markGap.value))
const laneIndex = (lane: Mark['lane']) => LANES.findIndex((l) => l.lane === lane)

const ticks = computed(() => {
  const step = props.hours / 3
  return Array.from({ length: 7 }, (_, i) => {
    const at = props.now + (i - 3) * step * 3_600_000
    return { x: (i / 6) * 100, text: tickText(formatDate(new Date(at).toISOString(), true, props.timeZone), props.hours) }
  })
})

const counts = computed(() => {
  const past = props.runs.filter((r) => r.at <= props.now)
  return {
    past: past.length,
    failed: past.filter((r) => r.status === 'Failed').length,
    planned: props.runs.filter((r) => r.at > props.now).length,
  }
})

const selected = ref<Mark | null>(null)
watch(marks, () => (selected.value = null))

const markLabel = (m: Mark) =>
  m.runs.length === 1
    ? `${m.runs[0].title}, ${m.runs[0].status === 'Idle' ? 'planned' : m.runs[0].status} at ${time(m.runs[0].at)}. Open it.`
    : `${m.runs.length} runs around ${time(m.runs[0].at)}, worst ${m.status}. Show them.`

const time = (at: number) => formatDate(new Date(at).toISOString(), true, props.timeZone)

const onMark = (m: Mark) => {
  if (m.runs.length === 1) router.push(m.runs[0].to)
  else selected.value = selected.value?.key === m.key ? null : m
}
</script>

<template>
  <div class="timeline">
    <div class="legend" aria-hidden="true">
      <span v-for="l in LEGEND" :key="l.status" class="legend-item">
        <v-icon size="14" :color="COLORS[l.status]">{{ ICONS[l.status] }}</v-icon>{{ l.text }}
      </span>
    </div>

    <div v-if="loading && runs.length === 0" class="skeleton-rail" aria-busy="true"></div>
    <template v-else>
      <div
        ref="railEl"
        class="rail"
        role="group"
        :aria-label="`Runs from ${rangeText(hours)} ago to ${rangeText(hours)} ahead: ${counts.past} ran, ${counts.failed} failed, ${counts.planned} planned.`"
      >
        <div class="future" aria-hidden="true"></div>
        <div v-for="(l, i) in LANES" :key="l.lane" class="lane" :style="{ top: `${(i + 0.5) * 25}%` }" aria-hidden="true">
          <span class="lane-name">{{ l.title }}</span>
        </div>
        <div class="now-line" aria-hidden="true"><span>now</span></div>
        <button
          v-for="m in marks"
          :key="m.key"
          type="button"
          class="mark"
          :class="{ active: selected?.key === m.key }"
          :style="{ left: `${m.left}%`, top: `${(laneIndex(m.lane) + 0.5) * 25}%`, color: COLORS[m.status] }"
          :aria-label="markLabel(m)"
          :title="markLabel(m)"
          :aria-expanded="m.runs.length > 1 ? selected?.key === m.key : undefined"
          @click="onMark(m)"
        >
          <v-icon size="18">{{ ICONS[m.status] }}</v-icon>
          <b v-if="m.runs.length > 1">{{ m.runs.length }}</b>
        </button>
        <p v-if="runs.length === 0" class="empty">No run in this window.</p>
      </div>
      <div class="axis" aria-hidden="true">
        <span v-for="t in ticks" :key="t.x" :style="{ left: `${t.x}%` }">{{ t.text }}</span>
      </div>

      <div v-if="selected" class="picked">
        <p class="picked-title">{{ selected.runs.length }} runs around {{ time(selected.runs[0].at) }}</p>
        <ul>
          <li v-for="r in selected.runs" :key="r.key">
            <StatusBadge :status="r.status" />
            <router-link :to="r.to">{{ r.title }}</router-link>
            <span class="muted">{{ time(r.at) }}{{ r.kind === 'cron' ? ' · cron' : '' }}</span>
          </li>
        </ul>
      </div>
    </template>
    <p v-if="note" class="note">{{ note }}</p>
  </div>
</template>

<style scoped>
.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 16px;
  font-size: 0.8rem;
  color: #bdbdbd;
  margin-bottom: 22px;
}
.legend-item {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}
.rail {
  position: relative;
  height: 168px;
  border-radius: 8px;
  background: rgba(255, 255, 255, 0.03);
  border: 1px solid rgba(255, 255, 255, 0.08);
  overflow: hidden;
}
.future {
  position: absolute;
  inset: 0 0 0 50%;
  background: rgba(255, 255, 255, 0.035);
}
.lane {
  position: absolute;
  left: 0;
  right: 0;
  border-top: 1px dashed rgba(255, 255, 255, 0.1);
}
.lane-name {
  position: absolute;
  left: 8px;
  top: -9px;
  font-size: 0.68rem;
  color: #9e9e9e;
  background: #262626;
  padding: 0 4px;
  border-radius: 3px;
}
.now-line {
  position: absolute;
  top: 0;
  bottom: 0;
  left: 50%;
  border-left: 2px solid #e0e0e0;
}
.now-line span {
  /* Above the rail, so it never sits on a mark of the top lane */
  position: absolute;
  top: -18px;
  left: 0;
  transform: translateX(-50%);
  font-size: 0.7rem;
  font-weight: 700;
  color: #e0e0e0;
}
.mark {
  position: absolute;
  transform: translate(-50%, -50%);
  display: inline-flex;
  align-items: center;
  gap: 1px;
  min-width: 24px;
  min-height: 24px;
  padding: 0 2px;
  border-radius: 12px;
  background: #2a2a2a;
  border: 1px solid transparent;
  cursor: pointer;
}
.mark b {
  font-size: 0.68rem;
  color: #e0e0e0;
}
.mark:hover,
.mark.active {
  border-color: currentColor;
}
.mark:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 2px;
}
.empty {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  margin: 0;
  color: #9e9e9e;
  font-size: 0.85rem;
}
.axis {
  position: relative;
  height: 20px;
  margin-top: 4px;
  font-size: 0.72rem;
  color: #9e9e9e;
}
.axis span {
  position: absolute;
  transform: translateX(-50%);
  white-space: nowrap;
}
.axis span:first-child {
  transform: none;
}
.axis span:last-child {
  transform: translateX(-100%);
}
/* A narrow screen has room for the start, now and the end only */
@media (max-width: 700px) {
  .axis span:nth-child(2),
  .axis span:nth-child(3),
  .axis span:nth-child(5),
  .axis span:nth-child(6) {
    display: none;
  }
}
.picked {
  margin-top: 10px;
  padding: 10px 12px;
  border-radius: 8px;
  background: rgba(255, 255, 255, 0.05);
  font-size: 0.82rem;
}
.picked-title {
  margin: 0 0 6px;
  font-weight: 700;
  color: #e0e0e0;
}
.picked ul {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: 4px;
}
.picked li {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.picked a {
  color: #64b5f6;
}
.muted {
  color: #9e9e9e;
}
.note {
  margin: 8px 0 0;
  font-size: 0.78rem;
  color: #9e9e9e;
}
.skeleton-rail {
  height: 168px;
  border-radius: 8px;
  background: rgba(255, 255, 255, 0.05);
}
</style>
