<script lang="ts" setup>
import { tickerService } from '@/http/services/tickerService'
import { formatDate } from '@/utilities/dateTimeParser'
import { summarizeJobStatuses, formatShare } from '@/utilities/jobStatistics'
import { priorityNote } from '@/utilities/priorityNote'
import { computed, onMounted, onUnmounted, ref, watch, type Ref } from 'vue'
import TickerNotificationHub, { methodName } from '@/hub/tickerNotificationHub'
import { useFunctionNameStore } from '@/stores/functionNames'
import { useDashboardStore } from '@/stores/dashboardStore'
import { useTimeZoneStore } from '@/stores/timeZoneStore'
import { Status } from '@/http/services/types/base/baseHttpResponse.types'
import { isAxiosError, isCancel } from 'axios'
import { ActionFailedError } from '@/http/base/actionResponse'
import type { LockHolderEntry } from '@/utilities/lockHolders'
import { overviewService, TIMELINE_CRONS, TIMELINE_JOBS, TIMELINE_RUNS_PER_CRON } from '@/http/services/overviewService'
import {
  attentionRows,
  nodeRows,
  statusName,
  timelineRuns,
  type CronSummary,
  type RawCron,
  type RawJob,
  type RawOccurrence,
  rangeText,
  TIMELINE_RANGES,
  attentionSummary,
  splitNodes,
  ATTENTION_VISIBLE,
  ATTENTION_HOURS,
  type AttentionData,
} from '@/utilities/overview'
import RunTimeline from '@/components/dashboard/RunTimeline.vue'

const getNextPlannedTicker = tickerService.getNextPlannedTicker()
const getOptions = tickerService.getOptions()
const getMachineJobs = tickerService.getMachineJobs()
const getJobStatusesPastWeek = tickerService.getJobStatusesPastWeek()
const getJobStatusesOverall = tickerService.getJobStatusesOverall()
const getTickerHostStatus = tickerService.getTickerHostStatus()

// What the overview reads when the page opens (Refresh reads it again); the host error and worker use update live.
// How far the timeline reaches each way from now: narrow to read a busy hour, wide to see a week or a month.
const timelineHours = ref(24)
const now = ref(Date.now())
const overviewLoading = ref(true)
const failedJobs = ref<{ total: number; items: RawJob[] } | null>(null)
const runningJobs = ref<RawJob[]>([])
const windowJobs = ref<RawJob[]>([])
const crons = ref<RawCron[]>([])
const cronSummaries = ref<CronSummary[]>([])
const cronRuns = ref<Record<string, RawOccurrence[]>>({})
const lockHolderEntries = ref<LockHolderEntry[]>([])

const loadOverview = async () => {
  overviewLoading.value = true
  now.value = Date.now()
  await loadSection(async () => {
    // Only the failures of the last ATTENTION_HOURS: older ones are in the Time Tickers list.
    const since = new Date(now.value - ATTENTION_HOURS * 3_600_000).toISOString()
    failedJobs.value = await overviewService.timeTickers(5, 'Failed', since)
  })
  await loadSection(async () => {
    runningJobs.value = (await overviewService.timeTickers(TIMELINE_JOBS, 'InProgress')).items
  })
  await loadSection(async () => {
    windowJobs.value = (await overviewService.timeTickers(TIMELINE_JOBS)).items
  })
  await loadSection(async () => {
    crons.value = await overviewService.crons()
    cronSummaries.value = await overviewService.cronSummaries(crons.value.map((c) => c.id))
    // Past runs: the crons that ran most recently first, and every cron whose last run failed.
    const recent = [...cronSummaries.value]
      .filter((x) => x.lastRun)
      .sort((a, b) => (b.lastRun ?? '').localeCompare(a.lastRun ?? ''))
      .slice(0, TIMELINE_CRONS)
    const failedIds = cronSummaries.value.filter((x) => statusName(x.lastStatus) === 'Failed').map((x) => x.id)
    const ids = [...new Set([...recent.map((x) => x.id), ...failedIds])]
    const runs: Record<string, RawOccurrence[]> = {}
    for (const id of ids) runs[id] = await overviewService.cronRuns(id, TIMELINE_RUNS_PER_CRON)
    cronRuns.value = runs
  })
  overviewLoading.value = false
}

const allWorkersBusy = computed(() => {
  const max = Number(getOptions.response.value?.maxConcurrency ?? 0)
  return max > 0 && Number(activeThreads.value) >= max
})

const attentionData = computed(() =>
  ({
    now: now.value,
    hostError: getOptions.response.value?.lastHostExceptionMessage,
    allWorkersBusy: allWorkersBusy.value,
    failed: failedJobs.value,
    running: runningJobs.value,
    failedCrons: cronSummaries.value
      .filter((x) => statusName(x.lastStatus) === 'Failed')
      .flatMap((summary) => {
        const cron = crons.value.find((c) => c.id === summary.id)
        if (!cron) return []
        const occurrence = (cronRuns.value[summary.id] ?? []).find((o) => o.id === summary.lastOccurrenceId) ?? null
        return [{ cron, summary, occurrence }]
      }),
    lockHolders: lockHolderEntries.value,
  }) satisfies AttentionData,
)
const attention = computed(() => attentionRows(attentionData.value))
const attentionCounts = computed(() => attentionSummary(attentionData.value))
// A long list shows its first rows; the rest opens on demand, so the card cannot push the page down.
const attentionExpanded = ref(false)
const attentionShown = computed(() => (attentionExpanded.value ? attention.value : attention.value.slice(0, ATTENTION_VISIBLE)))
const attentionHidden = computed(() => attention.value.length - attentionShown.value.length)

const runs = computed(() =>
  timelineRuns({
    now: now.value,
    hours: timelineHours.value,
    jobs: windowJobs.value,
    crons: crons.value,
    summaries: cronSummaries.value,
    occurrences: cronRuns.value,
  }),
)
const timelineNote = computed(
  () =>
    `Read from the latest ${TIMELINE_JOBS} time tickers with their chain jobs, the last ${TIMELINE_RUNS_PER_CRON} runs of up to ${TIMELINE_CRONS} crons, and the next run of each cron.`,
)

const nodes = computed(() =>
  nodeRows({
    now: now.value,
    lockHolders: lockHolderEntries.value,
    running: runningJobs.value,
    currentNode: getOptions.response.value?.currentMachine,
    hostRunning: getTickerHostStatus.response.value?.isRunning ?? null,
  }),
)
// Idle nodes are folded away: with many nodes the card would otherwise fill the page with rows that need nothing.
const nodeSplit = computed(() => splitNodes(nodes.value))
const idleNodesOpen = ref(false)
const nodesShown = computed(() => (idleNodesOpen.value ? [...nodeSplit.value.shown, ...nodeSplit.value.folded] : nodeSplit.value.shown))
const heartbeatKnown = computed(() => lockHolderEntries.value.some((e) => e.hasHeartbeat === true || e.hasHeartbeat === false))

const waiting = computed(() => {
  const count = (name: string) => statuses.value.find((x) => x.name === name)?.count ?? 0
  return { idle: count('Idle'), queued: count('Queued') }
})
const enabledCrons = computed(() => crons.value.filter((c) => c.isEnabled !== false).length)

let clock: ReturnType<typeof setInterval> | undefined
const functionNamesStore = useFunctionNameStore()
const dashboardStore = useDashboardStore()
const timeZoneStore = useTimeZoneStore()

// The hub sends the number as text. The value read on load is kept as text too, so the High Thread Usage check
// behaves as it does with the hub's value.
const activeThreads = ref<number | string>(0)

// Each section loads on its own: a request that fails (its error is shown by the HTTP layer) must not leave the
// sections after it, and the live updates registered below, without data.
const loadSection = async (load: () => Promise<unknown>) => {
  try {
    await load()
  } catch (error) {
    // An HTTP error is already reported by the HTTP layer; anything else (a bug while shaping the data) is logged.
    // Either way this section keeps its placeholder and the next one loads.
    if (!isAxiosError(error) && !isCancel(error) && !(error instanceof ActionFailedError)) {
      console.error('A section of the home page could not be loaded:', error)
    }
  }
}

onMounted(async () => {
  await loadSection(async () => {
    await getNextPlannedTicker.requestAsync()
    // Initialize dashboard store with the fetched data
    if (getNextPlannedTicker.response.value?.nextOccurrence) {
      dashboardStore.setNextOccurrence(getNextPlannedTicker.response.value.nextOccurrence)
    }
  })

  await loadSection(async () => {
    await getOptions.requestAsync()
    if (getOptions.response.value?.schedulerTimeZone) {
      timeZoneStore.setSchedulerTimeZone(getOptions.response.value.schedulerTimeZone)
    }
  })

  await loadSection(() =>
    getJobStatusesOverall.requestAsync().then((res) => {
      const total = res.reduce((sum, item) => sum + item.item2, 0)

      res.forEach((item) => {
        const status = statuses.value.find((x) => x.name === Status[item.item1 as any])

        if (status) {
          status.count = item.item2
          // Calculate percentage of total
          status.percentage = formatShare(item.item2, total)
        }
      })
    }),
  )

  await loadSection(() => getJobStatusesPastWeek.requestAsync())

  await loadSection(() =>
    getMachineJobs.requestAsync().then((res) => {
      lockHolderEntries.value = res
    }),
  )

  await loadSection(() =>
    functionNamesStore.loadData().then((res) => {
      functionItems.value = [] // Clear existing items
      res.value?.forEach((item) => {
        const request = item.functionRequestNamespace == '' ? '—' : item.functionRequestNamespace
        functionItems.value.push({
          function: item.functionName,
          request: request,
          priority: tickerTaskPriority[item.priority],
        })
      })
      // Reset pagination to first page when data changes
      currentFunctionsPage.value = 1
    }),
  )

  await loadOverview()
  clock = setInterval(() => (now.value = Date.now()), 60_000)

  // The hub sends the number only when it changes, so the page reads it once. Read last, just before the live updates
  // below take over.
  await loadSection(async () => {
    await getTickerHostStatus.requestAsync()
    const threads = getTickerHostStatus.response.value?.activeThreads
    if (threads !== undefined) activeThreads.value = String(threads)
  })

  TickerNotificationHub.onReceiveThreadsActive((threads: string) => {
    activeThreads.value = threads
  })

  TickerNotificationHub.onReceiveNextOccurrence((nextOccurrence: string) => {
    // The section may have failed to load; the store still gets the new value.
    if (getNextPlannedTicker.response.value) getNextPlannedTicker.updateProperty('nextOccurrence', nextOccurrence)
    dashboardStore.setNextOccurrence(nextOccurrence)
  })

  TickerNotificationHub.onReceiveHostExceptionMessage((message: string) => {
    if (getOptions.response.value) getOptions.updateProperty('lastHostExceptionMessage', message)
  })
})

// One scope for the whole statistics section: the past week answer of the server
const weekStats = computed(() => summarizeJobStatuses(getJobStatusesPastWeek.response.value))

onUnmounted(() => {
  if (clock) clearInterval(clock)
  TickerNotificationHub.stopReceiver(methodName.onReceiveThreadsActive)
  TickerNotificationHub.stopReceiver(methodName.onReceiveNextOccurrence)
  TickerNotificationHub.stopReceiver(methodName.onReceiveHostStatus)
  TickerNotificationHub.stopReceiver(methodName.onReceiveHostExceptionMessage)
})

const statuses: Ref<Array<{ name: string; count: number; percentage: string }>> = ref([
  { name: 'Idle', count: 0, percentage: '0' },
  { name: 'Queued', count: 0, percentage: '0' },
  { name: 'InProgress', count: 0, percentage: '0' },
  { name: 'Done', count: 0, percentage: '0' },
  { name: 'DueDone', count: 0, percentage: '0' },
  { name: 'Failed', count: 0, percentage: '0' },
  { name: 'Cancelled', count: 0, percentage: '0' },
  { name: 'Skipped', count: 0, percentage: '0' },
])

const warningMessage = ref(false)


watch(
  () => activeThreads.value === getOptions.response.value?.maxConcurrency,
  (isMax) => {
    if (isMax) {
      warningMessage.value = true
    } else {
      setTimeout(() => {
        warningMessage.value = false
      }, 3000)
    }
  },
  { immediate: true },
)

const seriesColors: { [key: string]: string } = {
  Idle: '#A9A9A9', // Dark Gray
  Queued: '#00CED1', // Dark Turquoise
  InProgress: '#6495ED', // Royal Blue
  Done: '#32CD32', // Lime Green
  DueDone: '#008000', // Green
  Failed: '#FF0000', // Red
  Cancelled: '#FFD700', // Gold/Yellow
  Skipped: '#BA68C8', // Medium Orchid (Purple)
}

const tickerTaskPriority: { [key: number]: string } = {
  0: 'LongRunning',
  1: 'High',
  2: 'Normal',
  3: 'Low',
}

const functionItems: Ref<
  Array<{
    function: string
    request: string
    priority: string
  }>
> = ref([])

// Pagination for Registered Functions
const functionsPerPage = ref(10)
const currentFunctionsPage = ref(1)

// Available page sizes
const availablePageSizes = [5, 10, 20, 50]

// Table headers for Vuetify data table
const functionHeaders = [
  { title: 'Function Name', key: 'function', sortable: true, minWidth: '200px' },
  { title: 'Request Namespace', key: 'request', sortable: true },
  { title: 'Priority', key: 'priority', sortable: true },
]

// Computed properties for pagination
const totalFunctionsPages = computed(() =>
  Math.ceil(functionItems.value.length / functionsPerPage.value),
)

// Handle Vuetify table options update
const handleTableOptionsUpdate = (options: any) => {
  if (options.itemsPerPage !== undefined) {
    functionsPerPage.value = options.itemsPerPage
  }
  if (options.page !== undefined) {
    currentFunctionsPage.value = options.page
  }
}

// Function to get visible page numbers for pagination
const getVisiblePageNumbers = () => {
  const total = totalFunctionsPages.value
  const current = currentFunctionsPage.value
  const delta = 2 // Number of pages to show on each side of current page

  let start = Math.max(1, current - delta)
  let end = Math.min(total, current + delta)

  // Adjust start and end to always show delta*2 + 1 pages when possible
  if (end - start < delta * 2) {
    if (start === 1) {
      end = Math.min(total, start + delta * 2)
    } else {
      start = Math.max(1, end - delta * 2)
    }
  }

  const pages = []
  for (let i = start; i <= end; i++) {
    pages.push(i)
  }

  return pages
}
</script>
<template>
  <div class="dashboard-container">
    <!-- Content Section -->
    <div class="dashboard-content">
      <div class="page-head">
        <div>
          <h1 class="page-title">Dashboard</h1>
          <p class="page-subtitle">What needs you now, what ran, and what comes next.</p>
        </div>
        <v-btn variant="tonal" color="primary" prepend-icon="mdi-refresh" :loading="overviewLoading" @click="loadOverview">
          Refresh
        </v-btn>
      </div>

      <!-- Needs attention -->
      <section class="content-card attention-card" aria-labelledby="attention-title">
        <div class="card-header">
          <h2 id="attention-title" class="card-title">
            <v-icon class="title-icon" :color="attention.length ? 'error' : 'success'">
              {{ attention.length ? 'mdi-alert-circle' : 'mdi-check-circle' }}
            </v-icon>
            Needs attention
            <span class="card-title-note">last {{ rangeText(ATTENTION_HOURS) }}</span>
          </h2>
          <p v-if="attentionCounts.length" class="card-subtitle attention-summary">{{ attentionCounts.join(' · ') }}</p>
        </div>
        <div v-if="overviewLoading && attention.length === 0" class="skeleton-text attention-skeleton"></div>
        <ul v-else-if="attention.length" id="attention-list" class="attention-list">
          <li v-for="row in attentionShown" :key="row.key" :class="row.severity">
            <v-icon size="20" :color="row.severity" class="attention-icon">
              {{ row.severity === 'error' ? 'mdi-close-circle' : 'mdi-alert' }}
            </v-icon>
            <div class="attention-text">
              <span class="attention-what">{{ row.what }}</span>
              <span v-if="row.detail" class="attention-detail">{{ row.detail }}</span>
            </div>
            <router-link v-if="row.action" :to="row.action.to" class="attention-action">{{ row.action.text }}</router-link>
          </li>
        </ul>
        <button
          v-if="attention.length > ATTENTION_VISIBLE"
          type="button"
          class="fold-toggle"
          aria-controls="attention-list"
          :aria-expanded="attentionExpanded"
          @click="attentionExpanded = !attentionExpanded"
        >
          <v-icon size="18">{{ attentionExpanded ? 'mdi-chevron-up' : 'mdi-chevron-down' }}</v-icon>
          {{ attentionExpanded ? 'Show less' : `Show ${attentionHidden} more` }}
        </button>
        <p v-if="!overviewLoading && attention.length === 0" class="attention-none">
          Nothing needs you now: in the last {{ rangeText(ATTENTION_HOURS) }} no time ticker failed and no cron's last
          run failed; no run is taking long and the scheduler reports no error.
        </p>
      </section>

      <!-- Timeline -->
      <section class="content-card timeline-card" aria-labelledby="timeline-title">
        <div class="card-header">
          <h2 id="timeline-title" class="card-title">
            <v-icon class="title-icon" color="primary">mdi-timeline-clock-outline</v-icon>
            Run timeline
          </h2>
          <p class="card-subtitle">
            What ran in the past {{ rangeText(timelineHours) }} and what is planned for the next
            {{ rangeText(timelineHours) }}. Select a mark to open its job; a mark with a number holds several runs.
          </p>
          <v-btn-toggle
            v-model="timelineHours"
            mandatory
            density="compact"
            variant="outlined"
            divided
            class="range-toggle"
            aria-label="How far the timeline reaches each way"
          >
            <v-btn v-for="r in TIMELINE_RANGES" :key="r.hours" :value="r.hours" size="small">{{ r.label }}</v-btn>
          </v-btn-toggle>
        </div>
        <RunTimeline
          :runs="runs"
          :now="now"
          :hours="timelineHours"
          :time-zone="timeZoneStore.effectiveTimeZone"
          :loading="overviewLoading"
          :note="timelineNote"
        />
      </section>

      <div class="overview-grid">
        <!-- Past 7 days -->
        <section class="content-card" aria-labelledby="week-title">
          <div class="card-header">
            <h2 id="week-title" class="card-title">
              <v-icon class="title-icon" color="primary">mdi-chart-bar</v-icon>
              Ended in the last 7 days
            </h2>
            <p class="card-subtitle">Time tickers and cron runs, by the time they ended.</p>
          </div>
          <div v-if="weekStats" class="kpis">
            <div class="kpi kpi-done">
              <span class="kpi-head"><v-icon size="16" color="success">mdi-check-circle</v-icon>Done</span>
              <b>{{ weekStats.successful }}</b>
              <span class="kpi-sub">{{ weekStats.successRate === null ? 'No run ended yet' : weekStats.successRate + '% of runs' }}</span>
            </div>
            <div class="kpi kpi-failed">
              <span class="kpi-head"><v-icon size="16" color="error">mdi-close-circle</v-icon>Failed</span>
              <b>{{ weekStats.failed }}</b>
              <span class="kpi-sub">
                <router-link v-if="weekStats.failed" to="/time-tickers?status=Failed">Show failed time tickers</router-link>
                <template v-else>None</template>
              </span>
            </div>
            <div class="kpi kpi-cancelled">
              <span class="kpi-head"><v-icon size="16" color="warning">mdi-cancel</v-icon>Cancelled</span>
              <b>{{ weekStats.cancelled }}</b>
              <span class="kpi-sub">{{ weekStats.finalJobs }} runs ended in all</span>
            </div>
          </div>
          <div v-else class="skeleton-text attention-skeleton"></div>
        </section>

        <!-- Right now -->
        <section class="content-card" aria-labelledby="now-title">
          <div class="card-header">
            <h2 id="now-title" class="card-title">
              <v-icon class="title-icon" color="primary">mdi-pulse</v-icon>
              Right now
            </h2>
            <p class="card-subtitle">On this node, {{ getOptions.response.value?.currentMachine || '…' }}.</p>
          </div>
          <dl class="kv">
            <dt>Next job</dt>
            <dd>
              {{
                dashboardStore.displayNextOccurrence === 'Not Scheduled' || dashboardStore.displayNextOccurrence == undefined
                  ? 'Nothing planned'
                  : formatDate(dashboardStore.displayNextOccurrence, true, timeZoneStore.effectiveTimeZone)
              }}
            </dd>
            <dt>Workers busy</dt>
            <dd :class="{ 'warn-text': allWorkersBusy }">
              {{ activeThreads }} of {{ getOptions.response.value?.maxConcurrency ?? '…' }}
            </dd>
            <dt>Waiting to start</dt>
            <dd>
              {{ waiting.idle }} planned, {{ waiting.queued }} queued
              <span class="muted">· {{ enabledCrons }} of {{ crons.length }} crons enabled</span>
            </dd>
            <dt>Scheduler</dt>
            <dd>
              <span v-if="getTickerHostStatus.response.value?.isRunning === false" class="warn-text">Stopped</span>
              <span v-else>Running</span>
            </dd>
            <dt>Last scheduler error</dt>
            <dd :class="{ 'error-text': !!getOptions.response.value?.lastHostExceptionMessage }">
              {{ getOptions.response.value?.lastHostExceptionMessage || 'None' }}
            </dd>
          </dl>
        </section>
      </div>

      <!-- Nodes -->
      <section class="content-card nodes-card" aria-labelledby="nodes-title">
        <div class="card-header">
          <h2 id="nodes-title" class="card-title">
            <v-icon class="title-icon" color="primary">mdi-server-network</v-icon>
            Nodes
          </h2>
          <p class="card-subtitle">
            The nodes known by the jobs they locked.
            {{ heartbeatKnown ? 'Heartbeats come from Redis.' : 'Without Redis there is no heartbeat: the last lock shows the last activity.' }}
          </p>
        </div>
        <div class="nodes-table-wrap">
          <table class="nodes-table">
            <thead>
              <tr>
                <th scope="col">Node</th>
                <th scope="col">State</th>
                <th scope="col">Last lock</th>
                <th v-if="heartbeatKnown" scope="col">Heartbeat</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="n in nodesShown" :key="n.name" :class="{ 'node-idle': nodeSplit.folded.includes(n) }">
                <th scope="row">
                  {{ n.name }} <span v-if="n.isThis" class="this-node">this node</span>
                </th>
                <td>
                  <span class="node-state" :class="n.state.toLowerCase()">
                    <v-icon size="14">{{
                      n.state === 'Running' ? 'mdi-play-circle' : n.state === 'Stopped' ? 'mdi-stop-circle' : 'mdi-pause-circle-outline'
                    }}</v-icon>
                    {{ n.stateText }}
                  </span>
                </td>
                <td>{{ n.lastLock }}</td>
                <td v-if="heartbeatKnown">
                  <span :class="n.heartbeat === 'no' ? 'error-text' : n.heartbeat === 'yes' ? 'ok-text' : 'muted'">
                    {{ n.heartbeat === 'yes' ? 'Alive' : n.heartbeat === 'no' ? 'No heartbeat' : 'Unknown' }}
                  </span>
                </td>
              </tr>
              <tr v-if="nodes.length === 0">
                <td colspan="4" class="muted">No node has locked a job yet.</td>
              </tr>
            </tbody>
          </table>
        </div>
        <button
          v-if="nodeSplit.folded.length"
          type="button"
          class="fold-toggle"
          :aria-expanded="idleNodesOpen"
          @click="idleNodesOpen = !idleNodesOpen"
        >
          <v-icon size="18">{{ idleNodesOpen ? 'mdi-chevron-up' : 'mdi-chevron-down' }}</v-icon>
          {{
            idleNodesOpen
              ? 'Hide the idle nodes'
              : `Show ${nodeSplit.folded.length} idle ${nodeSplit.folded.length === 1 ? 'node' : 'nodes'}`
          }}
        </button>
      </section>

      <!-- Main Content Grid -->
      <div class="content-grid">
        <!-- Status Overview -->
        <div class="content-card status-overview">
          <div class="card-header">
            <h2 class="card-title">
              <v-icon class="title-icon" color="primary">mdi-chart-donut-variant</v-icon>
              Status Distribution
            </h2>
            <p class="card-subtitle">All-time job status breakdown</p>
          </div>

          <div class="status-compact-list">
            <template v-if="getJobStatusesOverall.response.value !== undefined">
              <div v-for="status in statuses" :key="status.name" class="status-compact-row">
                <div class="status-compact-info">
                  <div
                    class="status-mini-dot"
                    :style="{ backgroundColor: seriesColors[status.name] }"
                  ></div>
                  <span class="status-compact-name">{{ status.name }}</span>
                </div>
                <div class="status-compact-values">
                  <span class="status-compact-count">{{ status.count }}</span>
                  <span class="status-compact-percentage">{{ status.percentage }}%</span>
                </div>
              </div>
            </template>
            <template v-else>
              <div v-for="i in 8" :key="i" class="status-compact-row">
                <div class="status-compact-info">
                  <div class="skeleton-circle status-dot-skeleton"></div>
                  <div class="skeleton-text status-name-skeleton"></div>
                </div>
                <div class="status-compact-values">
                  <div class="skeleton-text status-count-skeleton"></div>
                  <div class="skeleton-text status-percentage-skeleton"></div>
                </div>
              </div>
            </template>
          </div>
        </div>

        <!-- Functions Table -->
        <div class="content-card functions-table">
          <div class="card-header">
            <h2 class="card-title">
              <v-icon class="title-icon" color="primary">mdi-function-variant</v-icon>
              Registered Functions
            </h2>
            <p class="card-subtitle">{{ functionItems.length }} active function handlers</p>
          </div>

          <div class="table-container">
            <v-data-table
              :headers="functionHeaders"
              :items="functionItems"
              :items-per-page="functionsPerPage"
              :page="currentFunctionsPage"
              :items-per-page-options="availablePageSizes"
              class="functions-table-vuetify"
              density="compact"
              hover
              @update:options="handleTableOptionsUpdate"
            >
              <!-- Function Name Column -->
              <template v-slot:item.function="{ item }">
                <span class="function-name">{{ item.function }}</span>
              </template>

              <!-- Request Namespace Column -->
              <template v-slot:item.request="{ item }">
                <span class="namespace-text" :title="item.request">
                  {{ item.request }}
                </span>
              </template>

              <!-- Priority Column -->
              <template v-slot:item.priority="{ item }">
                <div
                  class="priority-badge"
                  :class="`priority-${item.priority.toLowerCase().replace('longrunning', 'long')}`"
                  :title="priorityNote(item.priority)"
                >
                  {{ item.priority }}
                </div>
              </template>

              <!-- Loading State -->
              <template v-slot:loading>
                <div class="loading-skeleton">
                  <div v-for="i in 5" :key="i" class="skeleton-row">
                    <div class="skeleton-text function-name-skeleton"></div>
                    <div class="skeleton-text namespace-skeleton"></div>
                    <div class="skeleton-text priority-skeleton"></div>
                  </div>
                </div>
              </template>
            </v-data-table>
          </div>
        </div>
      </div>

    </div>
  </div>
</template>
<style scoped>
/* Dashboard Container */
.dashboard-container {
  min-height: 100vh;
  background: linear-gradient(135deg, #212121 0%, #2d2d2d 100%);
  padding: 0;
  font-family:
    'Inter',
    -apple-system,
    BlinkMacSystemFont,
    sans-serif;
  position: relative;
  color: #e0e0e0;
}

/* Dashboard Content */
.dashboard-content {
  max-width: var(--dashboard-max-width);
  margin: 0 auto;
  padding: 20px 24px 16px 24px;
}

/* Metrics Grid */
.metrics-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
  gap: 16px;
  margin-bottom: 20px;
}

.metric-card {
  background: #2a2a2a;
  border-radius: 12px;
  padding: 16px;
  display: flex;
  align-items: center;
  gap: 12px;
  box-shadow: 0 2px 12px rgba(0, 0, 0, 0.4);
  border: 1px solid rgba(255, 255, 255, 0.1);
  transition: all 0.3s ease;
  position: relative;
  overflow: hidden;
}

.metric-card::before {
  content: '';
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  height: 3px;
  background: linear-gradient(90deg, transparent, rgba(255, 255, 255, 0.3), transparent);
}

.metric-card:hover {
  box-shadow: 0 8px 25px rgba(0, 0, 0, 0.6);
}

.primary-metric::before {
  background: linear-gradient(90deg, #3b82f6, #1d4ed8);
}
.info-metric::before {
  background: linear-gradient(90deg, #06b6d4, #0891b2);
}
.success-metric::before {
  background: linear-gradient(90deg, #10b981, #059669);
}
.warning-metric::before {
  background: linear-gradient(90deg, #f59e0b, #d97706);
}

.metric-icon {
  background: rgba(255, 255, 255, 0.1);
  border-radius: 8px;
  padding: 8px;
  display: flex;
  align-items: center;
  justify-content: center;
}

.metric-label {
  font-size: 0.875rem;
  font-weight: 600;
  color: #bdbdbd;
  margin: 0 0 4px 0;
  text-transform: none;
  letter-spacing: 0.5px;
}

.metric-value {
  font-size: 1.25rem;
  font-weight: 700;
  margin: 0;
  letter-spacing: -0.5px;
  color: #e0e0e0;
}

.primary-text {
  color: #64b5f6;
}
.info-text {
  color: #4dd0e1;
}
.success-text {
  color: #4caf50;
}
.warning-text {
  color: #ffb74d;
}

/* Statistics Section */
.stats-section {
  margin-bottom: 20px;
}

.section-title {
  font-size: 1.25rem;
  font-weight: 700;
  color: #e0e0e0;
  margin: 0 0 16px 0;
  display: flex;
  align-items: center;
  gap: 8px;
}

.section-icon {
  background: rgba(100, 181, 246, 0.2);
  border-radius: 6px;
  padding: 6px;
}

.stats-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
  gap: 16px;
}

.stat-card {
  background: #2a2a2a;
  border-radius: 12px;
  padding: 16px;
  box-shadow: 0 2px 12px rgba(0, 0, 0, 0.4);
  border: 1px solid rgba(255, 255, 255, 0.1);
  transition: all 0.3s ease;
}

.stat-card:hover {
  box-shadow: 0 6px 20px rgba(0, 0, 0, 0.6);
}

.stat-header {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-bottom: 12px;
}

.stat-title {
  font-size: 0.875rem;
  font-weight: 600;
  color: #bdbdbd;
  text-transform: none;
  letter-spacing: 0.5px;
}

.stat-number {
  font-size: 1.75rem;
  font-weight: 800;
  margin-bottom: 6px;
  letter-spacing: -0.5px;
}

.success-number {
  color: #4caf50;
}
.error-number {
  color: #f44336;
}
.info-number {
  color: #64b5f6;
}

.stat-trend {
  display: flex;
  align-items: center;
  gap: 4px;
}

.trend-text {
  font-size: 0.75rem;
  color: #bdbdbd;
  font-weight: 500;
}

/* Content Grid */
.content-grid {
  display: grid;
  grid-template-columns: 1fr 2fr;
  gap: 20px;
  margin-bottom: 20px;
}

.content-card {
  background: #2a2a2a;
  border-radius: 12px;
  padding: 20px;
  box-shadow: none;
  border: 1px solid rgba(255, 255, 255, 0.1);
  transition: all 0.3s ease;
}

.content-card:hover {
  box-shadow: 0 8px 25px rgba(0, 0, 0, 0.6);
}

.card-header {
  margin-bottom: 16px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
  padding-bottom: 12px;
}

.card-title {
  font-size: 1.125rem;
  font-weight: 700;
  color: #e0e0e0;
  margin: 0 0 6px 0;
  display: flex;
  align-items: center;
  gap: 8px;
}

.title-icon {
  background: rgba(100, 181, 246, 0.2);
  border-radius: 6px;
  padding: 4px;
}

.card-subtitle {
  font-size: 0.875rem;
  color: #bdbdbd;
  margin: 0;
  font-weight: 500;
}

/* Status Compact List */
.status-compact-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.status-compact-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 6px 8px;
  background: rgba(255, 255, 255, 0.05);
  border-radius: 6px;
  transition: all 0.2s ease;
}

.status-compact-row:hover {
  background: rgba(255, 255, 255, 0.1);
}

.status-compact-info {
  display: flex;
  align-items: center;
  gap: 8px;
}

.status-mini-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex-shrink: 0;
}

.status-compact-name {
  font-weight: 500;
  color: #e0e0e0;
  font-size: 0.75rem;
}

.status-compact-values {
  display: flex;
  align-items: center;
  gap: 8px;
}

.status-compact-count {
  font-weight: 600;
  color: #e0e0e0;
  font-size: 0.8rem;
  min-width: 20px;
  text-align: right;
}

.status-compact-percentage {
  font-size: 0.7rem;
  color: #bdbdbd;
  font-weight: 500;
  min-width: 30px;
  text-align: right;
}

/* Premium Table */
.table-container {
  background: rgba(0, 0, 0, 0.2);
  border-radius: 12px;
  overflow: hidden;
  border: 1px solid rgba(255, 255, 255, 0.1);
}

.table-scroll {
  max-height: 300px;
  overflow-y: auto;
}

.premium-table {
  width: 100%;
  border-collapse: collapse;
}

.premium-table th {
  background: rgba(100, 181, 246, 0.1);
  padding: 12px;
  text-align: left;
  font-weight: 700;
  font-size: 0.7rem;
  color: #bdbdbd;
  text-transform: none;
  letter-spacing: 0.5px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
}

.premium-table td {
  padding: 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.05);
  font-size: 0.8rem;
  color: #e0e0e0;
}

.table-row:hover {
  background: rgba(255, 255, 255, 0.05);
}

.function-name {
  font-weight: 600;
  color: #e0e0e0;
}

.namespace-text {
  color: #bdbdbd;
  max-width: 200px;
  display: inline-block;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.priority-badge {
  padding: 6px 12px;
  border-radius: 20px;
  font-size: 0.7rem;
  font-weight: 700;
  text-transform: none;
  letter-spacing: 0.5px;
}

.priority-high {
  background: rgba(244, 67, 54, 0.2);
  color: #f44336;
}

.priority-normal {
  background: rgba(100, 181, 246, 0.2);
  color: #64b5f6;
}

.priority-low {
  background: rgba(158, 158, 158, 0.2);
  color: #9e9e9e;
}

.priority-long {
  background: rgba(255, 183, 77, 0.2);
  color: #ffb74d;
}

/* Bottom Grid */
.attention-grid {
  display: grid;
  grid-template-columns: 3fr 2fr;
  gap: 20px;
  margin-bottom: 32px;
  align-items: start;
}

/* Machines */
.machines-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.machine-item {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 12px;
  background: rgba(255, 255, 255, 0.05);
  border-radius: 8px;
  transition: all 0.2s ease;
}

.machine-item:hover {
  background: rgba(255, 255, 255, 0.1);
  transform: translateX(2px);
}

.machine-indicator {
  display: flex;
  align-items: center;
}

.machine-dot {
  width: 10px;
  height: 10px;
  background: #4caf50;
  border-radius: 50%;
  animation: pulse-success 2s infinite;
}

.machine-info {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.machine-name {
  font-weight: 600;
  color: #e0e0e0;
  font-size: 0.875rem;
}

.machine-jobs {
  font-size: 0.75rem;
  color: #bdbdbd;
  font-weight: 500;
}

/* Alerts */
.alerts-container {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.alert {
  display: flex;
  align-items: flex-start;
  gap: 12px;
  padding: 16px;
  border-radius: 8px;
  border-left: 3px solid;
  transition: all 0.2s ease;
}

.alert:hover {
  transform: translateX(2px);
}

.alert-error {
  background: rgba(244, 67, 54, 0.1);
  border-left-color: #f44336;
}

.alert-warning {
  background: rgba(255, 183, 77, 0.1);
  border-left-color: #ffb74d;
}

.alert-success {
  background: rgba(76, 175, 80, 0.1);
  border-left-color: #4caf50;
}

.alert-icon {
  flex-shrink: 0;
  background: rgba(255, 255, 255, 0.1);
  border-radius: 6px;
  padding: 6px;
}

.alert-title {
  font-size: 0.875rem;
  font-weight: 700;
  color: #e0e0e0;
  margin: 0 0 4px 0;
}

.alert-message {
  font-size: 0.8rem;
  color: #bdbdbd;
  margin: 0;
  line-height: 1.4;
  overflow-wrap: anywhere;
}

.alert-content {
  min-width: 0;
}

.alert-links {
  list-style: none;
  display: flex;
  flex-wrap: wrap;
  gap: 4px 14px;
  margin: 6px 0 0;
  padding: 0;
  font-size: 0.8rem;
}

.alert-links a {
  color: #64b5f6;
  text-decoration: underline;
  text-underline-offset: 2px;
}

.alert-links a:hover,
.alert-links a:focus-visible {
  color: #90caf9;
}

/* Overview */
.page-head {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 16px;
  flex-wrap: wrap;
  margin-bottom: 20px;
}
.page-title {
  font-size: 1.6rem;
  font-weight: 700;
  color: #e0e0e0;
  margin: 0;
}
.page-subtitle {
  margin: 4px 0 0;
  color: #bdbdbd;
  font-size: 0.9rem;
}
.attention-card,
.timeline-card,
.nodes-card {
  margin-bottom: 20px;
}
.attention-list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: 8px;
}
.attention-list li {
  display: grid;
  grid-template-columns: auto 1fr auto;
  align-items: start;
  gap: 12px;
  padding: 12px 14px;
  border-radius: 8px;
  border-left: 3px solid;
}
.attention-list li.error {
  background: rgba(244, 67, 54, 0.1);
  border-left-color: #f44336;
}
.attention-list li.warning {
  background: rgba(255, 183, 77, 0.1);
  border-left-color: #ffb74d;
}
.attention-icon {
  margin-top: 1px;
}
.attention-text {
  display: grid;
  gap: 2px;
  min-width: 0;
}
.attention-what {
  font-weight: 700;
  color: #e0e0e0;
  font-size: 0.9rem;
  overflow-wrap: anywhere;
}
.attention-detail {
  color: #bdbdbd;
  font-size: 0.82rem;
  overflow-wrap: anywhere;
}
.attention-action {
  align-self: center;
  white-space: nowrap;
  color: #64b5f6;
  font-size: 0.85rem;
  font-weight: 600;
  text-decoration: underline;
  text-underline-offset: 2px;
}
.attention-action:hover,
.attention-action:focus-visible {
  color: #90caf9;
}
.card-title-note {
  margin-left: 8px;
  font-size: 0.8rem;
  font-weight: 500;
  color: #9e9e9e;
}
.attention-summary {
  color: #ef9a9a;
}
/* Opens the rows a card folds away */
.fold-toggle {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  margin-top: 12px;
  padding: 6px 10px;
  border: 1px solid rgba(255, 255, 255, 0.14);
  border-radius: 8px;
  background: none;
  color: #90caf9;
  font: inherit;
  font-size: 0.85rem;
  font-weight: 600;
  cursor: pointer;
}
.fold-toggle:hover {
  background: rgba(144, 202, 249, 0.08);
}
.fold-toggle:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 2px;
}
.node-idle th,
.node-idle td {
  color: #bdbdbd !important;
}
.attention-none {
  margin: 0;
  color: #bdbdbd;
  font-size: 0.9rem;
}
.attention-skeleton {
  height: 56px;
}
.overview-grid {
  display: grid;
  grid-template-columns: 3fr 2fr;
  gap: 20px;
  margin-bottom: 20px;
}
.overview-grid > * {
  min-width: 0;
}
.kpis {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
  gap: 12px;
}
.kpi {
  display: grid;
  gap: 4px;
  padding: 14px;
  border-radius: 8px;
  background: rgba(255, 255, 255, 0.04);
  border-top: 3px solid;
}
.kpi-done {
  border-top-color: #4caf50;
}
.kpi-failed {
  border-top-color: #f44336;
}
.kpi-cancelled {
  border-top-color: #ffb74d;
}
.kpi-head {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  font-size: 0.82rem;
  font-weight: 600;
  color: #bdbdbd;
}
.kpi b {
  font-size: 1.8rem;
  color: #e0e0e0;
  line-height: 1.1;
}
.kpi-sub {
  font-size: 0.78rem;
  color: #9e9e9e;
}
.kpi-sub a {
  color: #64b5f6;
}
.kv {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: 8px 16px;
  margin: 0;
  font-size: 0.88rem;
}
.kv dt {
  color: #9e9e9e;
}
.kv dd {
  margin: 0;
  color: #e0e0e0;
  overflow-wrap: anywhere;
}
.muted {
  color: #9e9e9e;
}
.warn-text {
  color: #ffb74d;
}
.error-text {
  color: #ef9a9a;
}
.ok-text {
  color: #81c784;
}
.nodes-table-wrap {
  overflow-x: auto;
}
.nodes-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.88rem;
}
.nodes-table th,
.nodes-table td {
  text-align: left;
  padding: 10px 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
  color: #e0e0e0;
}
.nodes-table thead th {
  color: #9e9e9e;
  font-weight: 600;
  font-size: 0.8rem;
}
.nodes-table tbody th {
  font-weight: 600;
}
.this-node {
  margin-left: 6px;
  padding: 1px 8px;
  border-radius: 10px;
  font-size: 0.72rem;
  font-weight: 600;
  background: rgba(100, 181, 246, 0.15);
  color: #90caf9;
}
.node-state {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}
.node-state.running {
  color: #81c784;
}
.node-state.idle {
  color: #bdbdbd;
}
.node-state.stopped {
  color: #ffb74d;
}

/* The range toggle sits at the end of the timeline header */
.timeline-card .card-header {
  position: relative;
}
.range-toggle {
  position: absolute;
  top: 0;
  right: 0;
}
@media (max-width: 768px) {
  /* On a phone the six ranges share the full width instead of scrolling */
  .range-toggle {
    position: static;
    margin-top: 8px;
    width: 100%;
    overflow: visible;
  }
  .range-toggle :deep(.v-btn) {
    flex: 1 1 0;
    min-width: 0;
    padding: 0 2px;
  }
}

/* Responsive Design */
@media (max-width: 1400px) {
  .header-content,
  .dashboard-content {
    padding-left: 32px;
    padding-right: 32px;
  }
}

@media (max-width: 1024px) {
  .content-grid {
    grid-template-columns: 1fr;
  }

  .attention-grid,
  .overview-grid {
    grid-template-columns: 1fr;
  }

  .header-content,
  .dashboard-content {
    padding-left: 24px;
    padding-right: 24px;
  }
}

@media (max-width: 768px) {
  .attention-list li {
    grid-template-columns: auto 1fr;
  }

  .attention-action {
    grid-column: 2;
    justify-self: start;
  }

  .header-content {
    flex-direction: column;
    align-items: stretch;
    text-align: center;
    padding-left: 16px;
    padding-right: 16px;
  }

  .dashboard-content {
    padding: 20px 16px 16px 16px;
  }

  .metrics-grid {
    grid-template-columns: 1fr;
  }

  .stats-grid {
    grid-template-columns: 1fr;
  }

  .action-buttons {
    justify-content: center;
  }
}

/* Skeleton Loading Animations */
@keyframes skeleton-loading {
  0% {
    background-position: -200px 0;
  }
  100% {
    background-position: calc(200px + 100%) 0;
  }
}

.skeleton-text {
  background: linear-gradient(
    90deg,
    rgba(255, 255, 255, 0.1) 25%,
    rgba(255, 255, 255, 0.2) 37%,
    rgba(255, 255, 255, 0.1) 63%
  );
  background-size: 400px 100%;
  animation: skeleton-loading 1.4s ease-in-out infinite;
  border-radius: 4px;
}

.skeleton-circle {
  background: linear-gradient(
    90deg,
    rgba(255, 255, 255, 0.1) 25%,
    rgba(255, 255, 255, 0.2) 37%,
    rgba(255, 255, 255, 0.1) 63%
  );
  background-size: 400px 100%;
  animation: skeleton-loading 1.4s ease-in-out infinite;
  border-radius: 50%;
}

/* Skeleton Specific Sizes */
.metric-value-skeleton {
  height: 20px;
  width: 80px;
}

.stat-number-skeleton {
  height: 28px;
  width: 60px;
  margin-bottom: 6px;
}

.status-dot-skeleton {
  width: 8px;
  height: 8px;
}

.status-name-skeleton {
  height: 12px;
  width: 60px;
}

.status-count-skeleton {
  height: 12px;
  width: 20px;
}

.status-percentage-skeleton {
  height: 12px;
  width: 30px;
}

.function-name-skeleton {
  height: 14px;
  width: 120px;
}

.namespace-skeleton {
  height: 14px;
  width: 150px;
}

.priority-skeleton {
  height: 18px;
  width: 60px;
  border-radius: 12px;
}

.machine-dot-skeleton {
  width: 10px;
  height: 10px;
}

.machine-name-skeleton {
  height: 14px;
  width: 100px;
  margin-bottom: 4px;
}

.machine-jobs-skeleton {
  height: 12px;
  width: 60px;
}

/* Scrollbar Styling */
.table-scroll::-webkit-scrollbar {
  width: 6px;
}

.table-scroll::-webkit-scrollbar-track {
  background: rgba(var(--v-theme-surface), 0.1);
  border-radius: 3px;
}

.table-scroll::-webkit-scrollbar-thumb {
  background: rgba(var(--v-theme-primary), 0.3);
  border-radius: 3px;
}

.table-scroll::-webkit-scrollbar-thumb:hover {
  background: rgba(var(--v-theme-primary), 0.5);
}

/* Vuetify Table Styles */
.functions-table-vuetify {
  background: transparent !important;
  border-radius: 12px !important;
  overflow: hidden !important;
  box-shadow: 0 2px 12px rgba(0, 0, 0, 0.4) !important;
  border: 1px solid rgba(255, 255, 255, 0.1) !important;
}

.functions-table-vuetify .v-data-table__wrapper {
  background: transparent !important;
}

.functions-table-vuetify .v-data-table-header {
  background: #2a2a2a !important;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1) !important;
  padding: 0 !important;
}

.functions-table-vuetify .v-data-table-header th {
  color: #bdbdbd !important;
  font-weight: 600 !important;
  font-size: 0.875rem !important;
  text-transform: none !important;
  letter-spacing: 0.5px !important;
  padding: 16px !important;
  border-bottom: none !important;
  background: transparent !important;
}

.functions-table-vuetify .v-data-table__tr {
  background: transparent !important;
  border-bottom: 1px solid rgba(255, 255, 255, 0.05) !important;
  transition: all 0.3s ease !important;
}

.functions-table-vuetify .v-data-table__tr:hover {
  background: rgba(255, 255, 255, 0.05) !important;
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.2) !important;
}

.functions-table-vuetify .v-data-table__td {
  padding: 16px !important;
  border-bottom: none !important;
  color: #e0e0e0 !important;
  background: transparent !important;
}

.functions-table-vuetify .v-data-table-footer {
  background: #2a2a2a !important;
  border-top: 1px solid rgba(255, 255, 255, 0.1) !important;
  color: #bdbdbd !important;
  padding: 16px !important;
}

.functions-table-vuetify .v-data-table-footer .v-data-table-footer__items-per-page {
  color: #bdbdbd !important;
  font-size: 0.875rem !important;
  font-weight: 500 !important;
}

.functions-table-vuetify .v-data-table-footer .v-data-table-footer__items-per-page .v-select {
  color: #bdbdbd !important;
}

.functions-table-vuetify .v-data-table-footer .v-data-table-footer__items-per-page .v-field {
  background: rgba(255, 255, 255, 0.05) !important;
  border: 1px solid rgba(255, 255, 255, 0.1) !important;
  border-radius: 8px !important;
}

.functions-table-vuetify .v-data-table-footer .v-data-table-footer__items-per-page .v-field__input {
  color: #bdbdbd !important;
}

.functions-table-vuetify .v-data-table-footer .v-data-table-footer__pagination {
  color: #bdbdbd !important;
  font-size: 0.875rem !important;
  font-weight: 500 !important;
}

.functions-table-vuetify .v-data-table-footer .v-btn {
  color: #bdbdbd !important;
  background: rgba(255, 255, 255, 0.05) !important;
  border: 1px solid rgba(255, 255, 255, 0.1) !important;
  border-radius: 6px !important;
  transition: all 0.2s ease !important;
  min-width: 32px !important;
  height: 32px !important;
}

.functions-table-vuetify .v-data-table-footer .v-btn:hover {
  background: rgba(255, 255, 255, 0.1) !important;
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.2) !important;
}

.functions-table-vuetify .v-data-table-footer .v-btn--variant-elevated {
  background: var(--v-theme-primary) !important;
  color: white !important;
  border-color: var(--v-theme-primary) !important;
}

.functions-table-vuetify .v-data-table-footer .v-btn--variant-elevated:hover {
  background: var(--v-theme-primary) !important;
  box-shadow: 0 4px 12px rgba(var(--v-theme-primary), 0.3) !important;
}

.functions-table-vuetify .v-data-table-footer .v-btn:disabled {
  opacity: 0.5 !important;
  cursor: not-allowed !important;
}

/* Loading Skeleton */
.loading-skeleton {
  padding: 16px;
}

.skeleton-row {
  display: flex;
  gap: 16px;
  margin-bottom: 12px;
}

.skeleton-row .skeleton-text {
  flex: 1;
}

/* Pagination Styles */
.pagination-container {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 12px;
  padding: 12px 0;
  border-top: 1px solid rgba(255, 255, 255, 0.1);
  margin-top: 12px;
}

.pagination-info {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 16px;
  flex-wrap: wrap;
}

.pagination-text {
  font-size: 0.875rem;
  color: #bdbdbd;
  font-weight: 500;
}

.page-size-selector {
  display: flex;
  align-items: center;
  gap: 8px;
}

.page-size-label {
  font-size: 0.875rem;
  color: #bdbdbd;
  font-weight: 500;
}

.page-size-select {
  min-width: 80px;
  max-width: 100px;
}

.pagination-controls {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  justify-content: center;
}

.pagination-btn {
  font-weight: 500;
  text-transform: none;
  border-radius: 6px;
  transition: all 0.2s ease;
  min-width: auto;
  padding: 6px 12px;
  font-size: 0.875rem;
}

.pagination-btn:hover:not(:disabled) {
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.2);
}

.pagination-btn:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.page-numbers {
  display: flex;
  align-items: center;
  gap: 2px;
}

.page-number-btn {
  min-width: 40px;
  height: 40px;
  border-radius: 8px;
  font-weight: 500;
  transition: all 0.2s ease;
}

.page-number-btn:hover:not(:disabled) {
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.2);
}

.page-number-btn:not(.v-btn--variant-elevated):hover {
  background: rgba(255, 255, 255, 0.1);
}

/* Responsive pagination */
@media (max-width: 768px) {
  .pagination-info {
    flex-direction: column;
    gap: 16px;
  }

  .pagination-controls {
    flex-direction: column;
    gap: 8px;
  }

  .page-numbers {
    order: -1;
  }

  .pagination-btn {
    width: 100%;
    max-width: 200px;
  }

  .page-size-selector {
    justify-content: center;
  }
}

.content-grid > *,
.attention-grid > * {
  min-width: 0;
}

/* A long function name wraps inside its cell instead of pushing the other columns out of view. */
.function-name {
  overflow-wrap: anywhere;
}
</style>
