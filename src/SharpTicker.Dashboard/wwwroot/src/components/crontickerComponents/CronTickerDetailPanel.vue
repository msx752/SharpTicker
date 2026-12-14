<script setup lang="ts">
// The details of one cron ticker in a panel on the right: its schedule, its latest runs with their errors, its settings
// and what can be done with it. Beside the list on a wide screen, over it on a narrow one. The list owns the actions.
import { computed, nextTick, onUnmounted, ref, watch } from 'vue'
import { useDisplay } from 'vuetify'
import type { GetCronTickerResponse } from '@/http/services/types/cronTickerService.types'
import { overviewService } from '@/http/services/overviewService'
import { describeSchedule } from '@/utilities/cronSchedule'
import { formatDate, formatTime } from '@/utilities/dateTimeParser'
import { relativeTime } from '@/utilities/relativeTime'
import { copyText } from '@/utilities/clipboard'
import { exceptionParts, PANEL_BESIDE_LIST_MIN_WIDTH } from '@/utilities/jobDetail'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { statusName, toMs, type RawOccurrence } from '@/utilities/overview'
import { cronRunNowReason } from '@/utilities/rowActions'

type CronRow = GetCronTickerResponse & {
  lastRunAt?: string
  nextRunAt?: string
  lastStatus?: number
  lastOccurrenceId?: string
}

const props = defineProps<{
  open: boolean
  cronId: string | null
  cron: CronRow | null
  timeZone?: string
  runningNow: boolean
  /** Changes when the list is read again, so the runs are read again too. */
  version: number
}>()

const emit = defineEmits<{
  (e: 'close'): void
  (e: 'edit'): void
  (e: 'run-now'): void
  (e: 'toggle'): void
  (e: 'delete'): void
  (e: 'all-runs'): void
}>()

const RUNS_SHOWN = 10
const COLORS: Record<string, string> = {
  Idle: '#9e9e9e',
  Queued: '#26c6da',
  InProgress: '#64b5f6',
  Done: '#66bb6a',
  DueDone: '#2e7d32',
  Failed: '#ef5350',
  Cancelled: '#ffb74d',
  Skipped: '#ba68c8',
}

const { width } = useDisplay()
const wide = computed(() => width.value >= PANEL_BESIDE_LIST_MIN_WIDTH)
const panelWidth = computed(() => (wide.value ? 480 : Math.min(520, width.value)))

const heading = ref<HTMLElement | null>(null)
const copied = ref(false)
const runs = ref<RawOccurrence[]>([])
const runsLoading = ref(false)
const runsFailed = ref(false)

// The latest runs, read when a cron is shown and again when the list is read again; a late answer is ignored.
watch(
  () => [props.open ? props.cron?.id : undefined, props.version, props.cron?.lastRunAt] as const,
  async ([id]) => {
    copied.value = false
    if (!id) {
      runs.value = []
      return
    }
    runsLoading.value = runs.value.length === 0
    runsFailed.value = false
    try {
      const list = await overviewService.cronRuns(id, RUNS_SHOWN)
      if (props.cron?.id !== id) return
      // Latest first, whatever order the store returns them in.
      runs.value = [...list].sort((x, y) => (toMs(y.executionTime) ?? 0) - (toMs(x.executionTime) ?? 0))
    } catch {
      if (props.cron?.id === id) runsFailed.value = true
    } finally {
      if (props.cron?.id === id) runsLoading.value = false
    }
  },
  { immediate: true },
)

// Focus: the heading when the panel opens, back to what opened it (or the cron's name in the list) when it closes.
let opener: HTMLElement | null = null
let shownId: string | null = null
const nameInList = (id: string | null) =>
  id ? document.querySelector<HTMLElement>(`.function-open[data-cron-id="${CSS.escape(id)}"]`) : null
watch(
  () => [props.open, props.cron?.id ?? props.cronId] as const,
  async ([open], previous) => {
    const wasOpen = previous?.[0] ?? false
    if (!open) {
      if (wasOpen) {
        const target = opener?.isConnected ? opener : nameInList(shownId)
        const active = document.activeElement as HTMLElement | null
        if (target) target.focus()
        else if (active?.closest('.cron-detail-panel')) active.blur()
      }
      opener = null
      return
    }
    shownId = props.cron?.id ?? props.cronId
    if (!wasOpen) {
      const active = document.activeElement as HTMLElement | null
      opener = active && active !== document.body && !active.closest('.cron-detail-panel') ? active : null
    }
    await nextTick()
    heading.value?.focus()
  },
  { immediate: true },
)

const onKeydown = (e: KeyboardEvent) => {
  if (e.key !== 'Escape' || !props.open || e.defaultPrevented) return
  if (document.querySelector('.v-overlay--active .v-dialog, .v-dialog.v-overlay--active')) return
  emit('close')
}
watch(
  () => props.open,
  (open) => {
    if (open) window.addEventListener('keydown', onKeydown)
    else window.removeEventListener('keydown', onKeydown)
  },
  { immediate: true },
)
onUnmounted(() => window.removeEventListener('keydown', onKeydown))

const date = (iso: string | null | undefined) => (iso && toMs(iso) !== null ? formatDate(iso, true, props.timeZone) : '')
const copyId = async () => {
  if (props.cron) copied.value = await copyText(props.cron.id)
}

const schedule = computed(() => (props.cron ? describeSchedule(props.cron.expression) : null))
const runNowReason = computed(() => (props.cron ? cronRunNowReason(props.cron.isEnabled) : null))

const shownRuns = computed(() =>
  runs.value.map((o) => {
    const status = statusName(o.status) ?? 'Idle'
    const ran = toMs(o.executedAt) !== null && status !== 'Skipped'
    const elapsed = Number((o as { elapsedTime?: number }).elapsedTime ?? 0)
    return {
      id: o.id,
      status,
      color: COLORS[status],
      planned: date(o.executionTime),
      took: ran && status !== 'InProgress' ? formatTime(elapsed, true) : status === 'InProgress' ? 'Running' : '—',
      node: o.lockHolder || '—',
      error: status === 'Failed' ? (exceptionParts(o.exceptionMessage)?.message ?? '') : '',
      skipped: status === 'Skipped' ? ((o as { skippedReason?: string }).skippedReason ?? '') : '',
    }
  }),
)
const failedOfShown = computed(() => shownRuns.value.filter((r) => r.status === 'Failed').length)

// The next run in words, kept current. Right after a run the list may still hold the time that just passed until it
// reloads: that reads as "due now", not as a next run in the past.
const clock = ref(Date.now())
const clockTimer = setInterval(() => (clock.value = Date.now()), 5_000)
onUnmounted(() => clearInterval(clockTimer))
const nextRunWhen = computed(() => {
  const at = toMs(props.cron?.nextRunAt)
  if (at === null) return ''
  return at <= clock.value ? 'due now' : relativeTime(props.cron?.nextRunAt, clock.value)
})
</script>

<template>
  <v-navigation-drawer
    :model-value="open"
    location="right"
    :temporary="!wide"
    :scrim="!wide"
    :width="panelWidth"
    disable-route-watcher
    class="cron-detail-panel"
    aria-labelledby="cron-detail-title"
    @update:model-value="(v: boolean) => !v && emit('close')"
  >
    <div class="panel-body">
      <div class="panel-head">
        <div class="head-text">
          <h2 id="cron-detail-title" ref="heading" tabindex="-1" class="panel-title">
            {{ cron ? cron.function : 'Cron ticker' }}
          </h2>
          <div v-if="cron" class="panel-subtitle">
            {{ schedule || 'Custom schedule' }} · <span class="mono">{{ cron.expression }}</span>
            <span v-if="timeZone" class="muted"> · {{ timeZone }}</span>
          </div>
          <div v-if="cron?.description" class="panel-subtitle">{{ cron.description }}</div>
          <div v-if="cron" class="job-id">
            <span class="mono">{{ cron.id }}</span>
            <v-btn
              size="x-small"
              variant="text"
              :icon="copied ? 'mdi-check' : 'mdi-content-copy'"
              :aria-label="copied ? 'Id copied' : 'Copy the id'"
              :title="copied ? 'Copied' : 'Copy the id'"
              @click="copyId"
            />
          </div>
        </div>
        <v-btn icon="mdi-close" variant="text" size="small" aria-label="Close the details" @click="emit('close')" />
      </div>

      <div v-if="!cron" class="panel-section">
        <p class="muted">
          This cron ticker is not in the list as it is shown now. It may be on another page, hidden by the filter, or
          deleted.
        </p>
        <v-btn variant="outlined" size="small" @click="emit('close')">Close</v-btn>
      </div>

      <template v-else>
        <div class="panel-section">
          <div class="state-row">
            <v-chip
              size="small"
              variant="tonal"
              :color="cron.isEnabled ? 'success' : 'warning'"
              :prepend-icon="cron.isEnabled ? 'mdi-check-circle-outline' : 'mdi-pause-circle-outline'"
            >
              {{ cron.isEnabled ? 'Enabled' : 'Disabled' }}
            </v-chip>
            <span v-if="cron.isEnabled && cron.nextRunAt" class="muted">
              Next run {{ nextRunWhen }}, {{ date(cron.nextRunAt) }}
            </span>
            <span v-else-if="!cron.isEnabled" class="muted">No run is planned while it is disabled.</span>
          </div>
          <div class="actions">
            <v-btn
              size="small"
              variant="tonal"
              color="primary"
              prepend-icon="mdi-play-outline"
              :loading="runningNow"
              :disabled="!!runNowReason || runningNow"
              :title="runNowReason ?? 'Run it once now; the schedule does not change'"
              @click="emit('run-now')"
            >
              Run now
            </v-btn>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-pencil" @click="emit('edit')">Edit</v-btn>
            <v-btn
              size="small"
              variant="outlined"
              :prepend-icon="cron.isEnabled ? 'mdi-pause' : 'mdi-play'"
              @click="emit('toggle')"
            >
              {{ cron.isEnabled ? 'Disable' : 'Enable' }}
            </v-btn>
            <v-btn size="small" variant="outlined" color="error" prepend-icon="mdi-delete-outline" @click="emit('delete')">
              Delete
            </v-btn>
          </div>
          <p v-if="runNowReason" class="hint">{{ runNowReason }}</p>
        </div>

        <div class="panel-section">
          <div class="section-head">
            <h3 class="section-title">
              Latest runs<span v-if="failedOfShown" class="failed-count"> · {{ failedOfShown }} failed</span>
            </h3>
            <button type="button" class="link" @click="emit('all-runs')">All runs and charts</button>
          </div>
          <div v-if="runsLoading" class="muted">Loading the runs…</div>
          <div v-else-if="runsFailed" class="muted">The runs could not be loaded.</div>
          <div v-else-if="shownRuns.length === 0" class="muted">It has not run yet.</div>
          <table v-else class="runs">
            <thead>
              <tr>
                <th scope="col">Status</th>
                <th scope="col">Planned</th>
                <th scope="col">Took</th>
                <th scope="col">Node</th>
              </tr>
            </thead>
            <tbody>
              <template v-for="r in shownRuns" :key="r.id">
                <tr>
                  <td>
                    <StatusBadge :status="r.status" />
                  </td>
                  <td>{{ r.planned }}</td>
                  <td>{{ r.took }}</td>
                  <td class="mono node">{{ r.node }}</td>
                </tr>
                <tr v-if="r.error || r.skipped" class="run-note">
                  <td colspan="4">
                    <span :class="r.error ? 'err' : 'muted'">{{ r.error || r.skipped }}</span>
                  </td>
                </tr>
              </template>
            </tbody>
          </table>
        </div>

        <div class="panel-section">
          <h3 class="section-title">Settings</h3>
          <dl class="facts">
            <dt>Retries</dt>
            <dd>
              <template v-if="cron.retries > 0">
                {{ cron.retries }}<span v-if="cron.retryIntervals?.length" class="muted">
                  , waiting {{ (cron.retryIntervals as string[]).join(', ') }}</span
                >
              </template>
              <template v-else>None</template>
            </dd>
            <dt>Request type</dt>
            <dd>{{ cron.requestType && cron.requestType !== '—' ? cron.requestType : 'None' }}</dd>
            <dt>Defined in</dt>
            <dd>{{ cron.initIdentifier ? 'Code (seeded at start)' : 'The dashboard or the API' }}</dd>
            <dt>Created</dt>
            <dd>{{ cron.createdAt || '—' }}</dd>
            <dt>Updated</dt>
            <dd>{{ cron.updatedAt || '—' }}</dd>
          </dl>
        </div>
      </template>
    </div>
  </v-navigation-drawer>
</template>

<style scoped>
.cron-detail-panel {
  background: #2a2a2a !important;
  border-left: 1px solid rgba(255, 255, 255, 0.1) !important;
  color: #e0e0e0;
}
.panel-body {
  padding: 16px 20px 32px;
}
.panel-head {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  padding-bottom: 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
}
.head-text {
  flex: 1;
  min-width: 0;
}
.panel-title {
  font-size: 1.125rem;
  font-weight: 700;
  margin: 0;
  overflow-wrap: anywhere;
  outline: none;
}
.panel-subtitle {
  font-size: 0.875rem;
  color: #bdbdbd;
  font-weight: 500;
  margin-top: 2px;
  overflow-wrap: anywhere;
}
.job-id {
  display: flex;
  align-items: center;
  gap: 2px;
  color: #9e9e9e;
  font-size: 0.75rem;
}
.mono {
  font-family: 'JetBrains Mono', 'Monaco', 'Consolas', monospace;
}
.panel-section {
  padding: 14px 0;
  border-bottom: 1px solid rgba(255, 255, 255, 0.06);
}
.panel-section:last-child {
  border-bottom: 0;
}
.section-head {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 8px;
}
.section-title {
  font-size: 0.875rem;
  font-weight: 600;
  letter-spacing: 0.5px;
  color: #bdbdbd;
  margin: 0 0 8px;
}
.failed-count {
  color: #ef9a9a;
}
.state-row {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
.hint,
.muted {
  color: #9e9e9e;
  font-size: 0.8rem;
}
.hint {
  margin: 8px 0 0;
}
.link {
  color: #64b5f6;
  text-decoration: underline;
  text-underline-offset: 2px;
  font-size: 0.82rem;
  background: none;
  border: 0;
  padding: 0;
  cursor: pointer;
}
.link:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 2px;
}
.runs {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.8rem;
}
.runs th {
  text-align: left;
  color: #9e9e9e;
  font-weight: 600;
  padding: 4px 6px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
}
.runs td {
  padding: 6px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.05);
  vertical-align: top;
}
.runs .node {
  overflow-wrap: anywhere;
}
.run-status {
  white-space: nowrap;
  font-weight: 600;
}
.run-note td {
  padding-top: 0;
}
.err {
  color: #ff8a80;
  overflow-wrap: anywhere;
}
.facts {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: 6px 16px;
  margin: 0;
  font-size: 0.875rem;
}
.facts dt {
  color: #bdbdbd;
}
.facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}
</style>
