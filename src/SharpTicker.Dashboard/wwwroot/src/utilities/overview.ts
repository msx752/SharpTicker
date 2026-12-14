import { relativeTime } from '@/utilities/relativeTime'
import { exceptionParts } from '@/utilities/jobDetail'
import type { LockHolderEntry } from '@/utilities/lockHolders'

/**
 * The home page: what needs attention, the runs around now, and the nodes. Everything here works on the answers of
 * the existing endpoints as the server sends them (UTC times, numeric statuses), before any formatting.
 */

export const STATUS_NAMES = ['Idle', 'Queued', 'InProgress', 'Done', 'DueDone', 'Failed', 'Cancelled', 'Skipped'] as const
export type StatusName = (typeof STATUS_NAMES)[number]

export interface RawJob {
  id: string
  function: string
  description?: string | null
  status: number | string
  executionTime?: string | null
  executedAt?: string | null
  lockedAt?: string | null
  lockHolder?: string | null
  exceptionMessage?: string | null
  retries?: number | null
  retryCount?: number | null
  runCondition?: number | string | null
  parentId?: string | null
  children?: RawJob[] | null
}

export interface RawOccurrence {
  id: string
  status: number | string
  executionTime: string
  executedAt?: string | null
  lockHolder?: string | null
  exceptionMessage?: string | null
}

export interface RawCron {
  id: string
  function: string
  description?: string | null
  isEnabled?: boolean
}

export interface CronSummary {
  id: string
  nextRun: string | null
  lastRun: string | null
  lastStatus: number | null
  lastOccurrenceId: string | null
}

/** A status as its name, from the number the server sends or a name. */
export function statusName(value: number | string | null | undefined): StatusName | null {
  if (typeof value === 'number') return STATUS_NAMES[value] ?? null
  if (typeof value === 'string') {
    if ((STATUS_NAMES as readonly string[]).includes(value)) return value as StatusName
    const n = Number(value)
    if (value.trim() !== '' && Number.isInteger(n)) return STATUS_NAMES[n] ?? null
  }
  return null
}

/** A server time in milliseconds, or null when it is missing or the empty date (0001-01-01) the server sends. */
export function toMs(iso: string | null | undefined): number | null {
  if (!iso || iso.startsWith('0001-')) return null
  const hasZone = /([zZ]|[+-]\d\d:?\d\d)$/.test(iso)
  const time = new Date(hasZone ? iso : iso.replace(' ', 'T') + 'Z').getTime()
  return Number.isNaN(time) ? null : time
}

/** Every job of the list with its chain jobs, parent first, each with the id of its parent. */
export function flattenJobs(items: RawJob[] | null | undefined, parentId: string | null = null): RawJob[] {
  const all: RawJob[] = []
  for (const job of items ?? []) {
    all.push({ ...job, parentId: job.parentId ?? parentId })
    if (job.children?.length) all.push(...flattenJobs(job.children, job.id))
  }
  return all
}

export const label = (x: { function: string; description?: string | null }) =>
  x.description && x.description.trim() !== '' ? `${x.function} (${x.description})` : x.function

export const jobLink = (id: string, status?: string | null) =>
  `/time-tickers?${status ? `status=${encodeURIComponent(status)}&` : ''}id=${encodeURIComponent(id)}`
export const cronLink = (id: string) => `/cron-tickers?id=${encodeURIComponent(id)}`

const errorText = (text: string | null | undefined) => exceptionParts(text)?.message ?? ''
const minutes = (ms: number) => {
  const m = Math.floor(ms / 60_000)
  return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${m % 60} min`
}

// ---------------------------------------------------------------- needs attention

export interface AttentionRow {
  key: string
  severity: 'error' | 'warning'
  what: string
  detail: string
  action: { text: string; to: string } | null
}

export interface AttentionData {
  now: number
  hostError?: string | null
  allWorkersBusy?: boolean
  /** The latest failed time tickers planned in the last ATTENTION_HOURS (top level, with their chain jobs), and how many there are. */
  failed?: { total: number; items: RawJob[] } | null
  /** The running time tickers. */
  running?: RawJob[] | null
  /** Crons whose latest run ended Failed, with that run when it was read; only a run in the last ATTENTION_HOURS counts. */
  failedCrons?: { cron: RawCron; summary: CronSummary; occurrence?: RawOccurrence | null }[] | null
  lockHolders?: LockHolderEntry[] | null
}

export const FAILED_ROWS = 3
/** The most rows one kind of problem gets before the rest is counted in one row. */
export const KIND_ROWS = 3
/** "Needs attention" looks back this far for failures: an old failure is history, not something to act on now. */
export const ATTENTION_HOURS = 24
/** The Time Tickers list over the same look-back, so its count matches the card. */
const ATTENTION_LIST = '&window=last24h'
/** A run longer than this is called out as long-running. */
export const LONG_RUN_MS = 10 * 60_000

/** Text as a sentence: an error message without an end mark gets a full stop, so the next sentence reads apart. */
export function sentence(text: string | null | undefined): string {
  const t = (text ?? '').trim()
  return !t || /[.!?…:]$/.test(t) ? t : `${t}.`
}

/** The problems found in the data, before they become rows: each list in full, so the summary counts all of them. */
function attentionGroups(d: AttentionData) {
  const failed = d.failed?.items ?? []
  return {
    failed,
    failedTotal: Math.max(d.failed?.total ?? 0, failed.length),
    // Chain jobs that did not run because their parent failed, per failed parent.
    skipped: failed
      .map((parent) => ({ parent, jobs: (parent.children ?? []).filter((c) => statusName(c.status) === 'Skipped') }))
      .filter((x) => x.jobs.length > 0),
    crons: (d.failedCrons ?? []).filter(({ summary }) => {
      const last = toMs(summary.lastRun)
      return last !== null && d.now - last <= ATTENTION_HOURS * 3_600_000
    }),
    // LockedAt is renewed while a job runs (the in-progress lease), so the planned time is the start that is known.
    long: (d.running ?? []).filter((job) => {
      const planned = toMs(job.executionTime)
      return planned !== null && d.now - planned >= LONG_RUN_MS
    }),
    // Only known with Redis: without it hasHeartbeat is null and nothing is said.
    silentNodes: (d.lockHolders ?? []).filter((x) => x.hasHeartbeat === false),
  }
}

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`

/** A short count of each kind of problem, all of them, for the line under the heading. */
export function attentionSummary(d: AttentionData): string[] {
  const g = attentionGroups(d)
  const skippedJobs = g.skipped.reduce((n, x) => n + x.jobs.length, 0)
  return [
    d.hostError && d.hostError.trim() !== '' ? 'scheduler error' : '',
    g.failedTotal ? plural(g.failedTotal, 'failed time ticker', 'failed time tickers') : '',
    g.crons.length ? plural(g.crons.length, 'failed cron', 'failed crons') : '',
    skippedJobs ? plural(skippedJobs, 'skipped chain job', 'skipped chain jobs') : '',
    g.long.length ? plural(g.long.length, 'long run', 'long runs') : '',
    g.silentNodes.length ? plural(g.silentNodes.length, 'node without heartbeat', 'nodes without heartbeat') : '',
    d.allWorkersBusy ? 'all workers busy' : '',
  ].filter(Boolean)
}

/**
 * The rows of the "Needs attention" card. Each kind shows at most KIND_ROWS rows; the rest of that kind is one row that
 * says how many more there are and links to the list that holds them. Errors come before warnings.
 */
export function attentionRows(d: AttentionData): AttentionRow[] {
  const g = attentionGroups(d)
  const rows: AttentionRow[] = []

  if (d.hostError && d.hostError.trim() !== '') {
    rows.push({ key: 'host', severity: 'error', what: 'The scheduler reported an error', detail: errorText(d.hostError) || d.hostError, action: null })
  }

  for (const job of g.failed.slice(0, FAILED_ROWS)) {
    const attempts = (job.retries ?? 0) > 0 ? ` after ${(job.retryCount ?? 0) + 1} attempts` : ''
    const when = relativeTime(job.executedAt ?? null, d.now)
    const where = job.lockHolder ? ` on ${job.lockHolder}` : ''
    const error = errorText(job.exceptionMessage)
    rows.push({
      key: `failed-${job.id}`,
      severity: 'error',
      what: `${label(job)} failed${attempts}`,
      detail: [when ? `${when}${where}.` : '', error].filter(Boolean).join(' '),
      action: { text: 'Open the job', to: jobLink(job.id, 'Failed') },
    })
  }
  const moreFailed = g.failedTotal - Math.min(g.failed.length, FAILED_ROWS)
  if (moreFailed > 0) {
    rows.push({
      key: 'failed-more',
      severity: 'error',
      what: `${plural(moreFailed, 'more time ticker', 'more time tickers')} failed`,
      detail: 'Latest first in the list.',
      action: { text: 'Show failed time tickers', to: `/time-tickers?status=Failed${ATTENTION_LIST}` },
    })
  }

  for (const { cron, summary, occurrence } of g.crons.slice(0, KIND_ROWS)) {
    const when = relativeTime(summary.lastRun, d.now)
    const error = errorText(occurrence?.exceptionMessage)
    rows.push({
      key: `cron-${cron.id}`,
      severity: 'error',
      what: `${label(cron)} failed on its last run`,
      detail: [when ? `${when}${occurrence?.lockHolder ? ` on ${occurrence.lockHolder}` : ''}.` : '', sentence(error), summary.nextRun ? `Next run ${relativeTime(summary.nextRun, d.now)}.` : '']
        .filter(Boolean)
        .join(' '),
      action: { text: 'Open the cron', to: cronLink(cron.id) },
    })
  }
  if (g.crons.length > KIND_ROWS) {
    const more = g.crons.length - KIND_ROWS
    rows.push({
      key: 'cron-more',
      severity: 'error',
      what: `${plural(more, 'more cron', 'more crons')} failed on the last run`,
      detail: `${g.crons.slice(KIND_ROWS).map((x) => x.cron.function).slice(0, 5).join(', ')}${more > 5 ? ', …' : ''}`,
      action: { text: 'Show the crons', to: '/cron-tickers' },
    })
  }

  for (const { parent, jobs } of g.skipped.slice(0, KIND_ROWS)) {
    rows.push({
      key: `skipped-${parent.id}`,
      severity: 'warning',
      what: `${plural(jobs.length, 'chain job was', 'chain jobs were')} skipped`,
      detail: `${jobs.map((c) => c.function).join(', ')} ${jobs.length === 1 ? 'runs' : 'run'} only when ${parent.function} succeeds; it failed.`,
      action: { text: 'See the chain', to: jobLink(parent.id, 'Failed') },
    })
  }
  if (g.skipped.length > KIND_ROWS) {
    const more = g.skipped.length - KIND_ROWS
    rows.push({
      key: 'skipped-more',
      severity: 'warning',
      what: `${plural(more, 'more failed job', 'more failed jobs')} left chain jobs skipped`,
      detail: 'Their chains show which steps did not run.',
      action: { text: 'Show skipped jobs', to: `/time-tickers?status=Skipped${ATTENTION_LIST}` },
    })
  }

  for (const job of g.long.slice(0, KIND_ROWS)) {
    const planned = toMs(job.executionTime) as number
    rows.push({
      key: `long-${job.id}`,
      severity: 'warning',
      what: `${label(job)} is still running ${minutes(d.now - planned)} after its planned time`,
      detail: job.lockHolder ? `On ${job.lockHolder}. It may have started later than planned.` : 'It may have started later than planned.',
      action: { text: 'Open the job', to: jobLink(job.id, 'InProgress') },
    })
  }
  if (g.long.length > KIND_ROWS) {
    const more = g.long.length - KIND_ROWS
    rows.push({
      key: 'long-more',
      severity: 'warning',
      what: `${plural(more, 'more job runs', 'more jobs run')} long`,
      detail: `Each started at least ${minutes(LONG_RUN_MS)} after its planned time or is still running since.`,
      action: { text: 'Show running jobs', to: '/time-tickers?status=InProgress' },
    })
  }

  for (const node of g.silentNodes.slice(0, KIND_ROWS)) {
    const last = relativeTime(node.lastLockedAt ?? null, d.now)
    rows.push({
      key: `node-${node.item1}`,
      severity: 'warning',
      what: `Node ${node.item1} has no heartbeat`,
      detail: `${last ? `Its last lock was ${last}. ` : ''}A node that was shut down on purpose also shows here.`,
      action: null,
    })
  }
  if (g.silentNodes.length > KIND_ROWS) {
    const more = g.silentNodes.length - KIND_ROWS
    rows.push({
      key: 'node-more',
      severity: 'warning',
      what: `${plural(more, 'more node has', 'more nodes have')} no heartbeat`,
      detail: 'The Nodes card lists them all.',
      action: null,
    })
  }

  if (d.allWorkersBusy) {
    rows.push({
      key: 'busy',
      severity: 'warning',
      what: 'All workers are busy',
      detail: 'New runs wait until a worker is free.',
      action: null,
    })
  }

  // Errors first; the order within each severity stays as built.
  return [...rows.filter((r) => r.severity === 'error'), ...rows.filter((r) => r.severity === 'warning')]
}

/** How many rows the card shows before "Show more". */
export const ATTENTION_VISIBLE = 5

// ---------------------------------------------------------------- timeline

export type Lane = 'problem' | 'active' | 'done' | 'planned'
export const LANES: { lane: Lane; title: string }[] = [
  { lane: 'problem', title: 'Failed or cancelled' },
  { lane: 'active', title: 'Running or skipped' },
  { lane: 'done', title: 'Done' },
  { lane: 'planned', title: 'Planned' },
]

export function laneOf(status: StatusName): Lane {
  if (status === 'Failed' || status === 'Cancelled') return 'problem'
  if (status === 'Done' || status === 'DueDone') return 'done'
  if (status === 'Idle') return 'planned'
  return 'active' // Queued, InProgress, Skipped
}

export interface Run {
  key: string
  kind: 'time' | 'cron'
  title: string
  status: StatusName
  at: number
  to: string
}

export interface TimelineData {
  now: number
  hours: number
  jobs?: RawJob[] | null
  crons?: RawCron[] | null
  summaries?: CronSummary[] | null
  occurrences?: Record<string, RawOccurrence[]> | null
}

/** The runs between now - hours and now + hours: time tickers with their chain jobs, cron runs, and the next run of each cron. */
export function timelineRuns(d: TimelineData): Run[] {
  const from = d.now - d.hours * 3_600_000
  const to = d.now + d.hours * 3_600_000
  const runs: Run[] = []
  const inWindow = (t: number | null): t is number => t !== null && t >= from && t <= to

  for (const job of flattenJobs(d.jobs)) {
    const status = statusName(job.status)
    if (!status) continue
    const at = status === 'Idle' || status === 'Queued' || status === 'InProgress' ? toMs(job.executionTime) : (toMs(job.executedAt) ?? toMs(job.executionTime))
    if (!inWindow(at)) continue
    runs.push({ key: `t-${job.id}`, kind: 'time', title: label(job), status, at, to: jobLink(job.id) })
  }

  const cronById = new Map((d.crons ?? []).map((c) => [c.id, c]))
  for (const [cronId, list] of Object.entries(d.occurrences ?? {})) {
    const cron = cronById.get(cronId)
    if (!cron) continue
    for (const o of list) {
      const status = statusName(o.status)
      if (!status) continue
      const at = toMs(o.executedAt) ?? toMs(o.executionTime)
      if (!inWindow(at)) continue
      runs.push({ key: `o-${o.id}`, kind: 'cron', title: label(cron), status, at, to: cronLink(cron.id) })
    }
  }

  for (const s of d.summaries ?? []) {
    const cron = cronById.get(s.id)
    const at = toMs(s.nextRun)
    if (!cron || !inWindow(at) || at < d.now) continue
    runs.push({ key: `n-${s.id}`, kind: 'cron', title: label(cron), status: 'Idle', at, to: cronLink(cron.id) })
  }

  return runs.sort((a, b) => a.at - b.at)
}

export interface Mark {
  key: string
  lane: Lane
  /** Where the runs happened, in percent of the window. */
  x: number
  /** Where the mark is drawn, in percent: `x`, moved just enough that marks of one lane do not cover each other. */
  left: number
  /** The status shown: the worst of the runs in the mark. */
  status: StatusName
  runs: Run[]
}

const SEVERITY: StatusName[] = ['Failed', 'Cancelled', 'InProgress', 'Skipped', 'Queued', 'DueDone', 'Done', 'Idle']

/**
 * Runs of one lane closer than `gap` percent are drawn as one mark with a count. Past and future are never merged, so
 * two marks of one lane can still sit on both sides of now: those are drawn `gap` apart, so neither hides the other.
 */
export function timelineMarks(runs: Run[], now: number, hours: number, gap = 1.5): Mark[] {
  const from = now - hours * 3_600_000
  const span = hours * 2 * 3_600_000
  const marks: Mark[] = []
  const lastByLane = new Map<Lane, { mark: Mark; x2: number }>()
  for (const run of [...runs].sort((a, b) => a.at - b.at)) {
    const x = ((run.at - from) / span) * 100
    const lane = laneOf(run.status)
    const last = lastByLane.get(lane)
    if (last && x - last.x2 < gap && (last.x2 < 50) === (x < 50)) {
      last.mark.runs.push(run)
      last.x2 = x
      last.mark.x = (last.mark.x * (last.mark.runs.length - 1) + x) / last.mark.runs.length
      if (SEVERITY.indexOf(run.status) < SEVERITY.indexOf(last.mark.status)) last.mark.status = run.status
      continue
    }
    const mark: Mark = { key: run.key, lane, x, left: x, status: run.status, runs: [run] }
    marks.push(mark)
    lastByLane.set(lane, { mark, x2: x })
  }
  for (const lane of new Set(marks.map((m) => m.lane))) spreadLane(marks.filter((m) => m.lane === lane), gap)
  return marks
}

/** Moves the drawn place of a lane's marks (in time order) so they are at least `gap` apart and stay inside 0–100. */
function spreadLane(lane: Mark[], gap: number) {
  for (const m of lane) m.left = m.x
  for (let i = 1; i < lane.length; i++) lane[i].left = Math.max(lane[i].left, lane[i - 1].left + gap)
  const last = lane.length - 1
  if (last >= 0 && lane[last].left > 100) {
    lane[last].left = 100
    for (let i = last - 1; i >= 0; i--) lane[i].left = Math.min(lane[i].left, lane[i + 1].left - gap)
  }
}

// ---------------------------------------------------------------- nodes

export interface NodeRow {
  name: string
  isThis: boolean
  state: 'Running' | 'Idle' | 'Stopped'
  stateText: string
  lastLock: string
  heartbeat: 'yes' | 'no' | 'unknown'
}

export interface NodeData {
  now: number
  lockHolders?: LockHolderEntry[] | null
  running?: RawJob[] | null
  currentNode?: string | null
  hostRunning?: boolean | null
}

/**
 * One row per node the store knows by name (the lock holders), plus this node. Running counts the running time tickers
 * that node holds; Idle means it holds none of them.
 */
export function nodeRows(d: NodeData): NodeRow[] {
  const runningBy = new Map<string, number>()
  for (const job of flattenJobs(d.running)) {
    if (statusName(job.status) !== 'InProgress' || !job.lockHolder) continue
    runningBy.set(job.lockHolder, (runningBy.get(job.lockHolder) ?? 0) + 1)
  }
  const entries = [...(d.lockHolders ?? [])]
  if (d.currentNode && !entries.some((e) => e.item1 === d.currentNode)) entries.unshift({ item1: d.currentNode, item2: 0 })

  return entries.map((e) => {
    const isThis = !!d.currentNode && e.item1 === d.currentNode
    const count = runningBy.get(e.item1) ?? 0
    const stopped = isThis && d.hostRunning === false
    const state: NodeRow['state'] = stopped ? 'Stopped' : count > 0 ? 'Running' : 'Idle'
    return {
      name: e.item1,
      isThis,
      state,
      stateText: stopped
        ? 'Stopped: runs no new jobs'
        : count > 0
          ? `Running ${count} ${count === 1 ? 'job' : 'jobs'}`
          : 'Idle: no running job',
      lastLock: relativeTime(e.lastLockedAt ?? null, d.now) || '—',
      heartbeat: e.hasHeartbeat === true ? 'yes' : e.hasHeartbeat === false ? 'no' : 'unknown',
    }
  })
}

/**
 * The nodes worth seeing at once (this node, nodes running jobs, stopped nodes, nodes without heartbeat) and the idle
 * rest, which the card folds away. Running nodes come first, then the latest lock first.
 */
export function splitNodes(rows: NodeRow[]): { shown: NodeRow[]; folded: NodeRow[] } {
  const rank = (n: NodeRow) => (n.isThis ? 0 : n.state === 'Running' ? 1 : n.state === 'Stopped' || n.heartbeat === 'no' ? 2 : 3)
  const sorted = [...rows].sort((x, y) => rank(x) - rank(y))
  return { shown: sorted.filter((n) => rank(n) < 3), folded: sorted.filter((n) => rank(n) === 3) }
}

/** The reaches the timeline offers, each way from now. */
export const TIMELINE_RANGES: { hours: number; label: string; text: string }[] = [
  { hours: 1, label: '1 h', text: '1 hour' },
  { hours: 6, label: '6 h', text: '6 hours' },
  { hours: 12, label: '12 h', text: '12 hours' },
  { hours: 24, label: '24 h', text: '24 hours' },
  { hours: 24 * 7, label: 'Week', text: '7 days' },
  { hours: 24 * 30, label: 'Month', text: '30 days' },
]

/** A reach in words: "24 hours", "7 days". */
export function rangeText(hours: number): string {
  return TIMELINE_RANGES.find((r) => r.hours === hours)?.text ?? `${hours} hours`
}

/**
 * The label of an axis tick, cut from a formatted date ("dd/MM/yyyy HH:mm:ss"): the time within a day, the day and the
 * time across a day, the day alone across a week or more.
 */
export function tickText(formatted: string, hours: number): string {
  const [day = '', time = ''] = formatted.split(' ')
  const dayMonth = day.slice(0, 5)
  const hhmm = time.slice(0, 5)
  if (hours < 24) return hhmm
  if (hours < 24 * 7) return `${dayMonth} ${hhmm}`
  return dayMonth
}
