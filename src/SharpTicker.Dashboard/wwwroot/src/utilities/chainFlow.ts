/**
 * A chain of time tickers as the detail panel shows it: the whole tree from its first job, with the job that is open
 * marked, the jobs that run before it and after it told apart, and each step's condition and outcome in words.
 */

export interface ChainJob {
  id: string
  function: string
  description?: string | null
  status?: string | number | null
  runCondition?: string | number | null
  batchRunCondition?: string | number | null
  skippedReason?: string | null
  children?: ChainJob[] | null
}

export type Relation = 'before' | 'current' | 'after' | 'side'

export interface ChainRow {
  job: ChainJob
  depth: number
  relation: Relation
  /** When this step runs, in words; null for the first job. */
  condition: string | null
  /** Why a step did not run or is still waiting; null when its status says enough. */
  note: string | null
  /** Whether a later sibling follows at this depth, for drawing the tree lines. */
  last: boolean
}

const STATUS_NAMES = ['Idle', 'Queued', 'InProgress', 'Done', 'DueDone', 'Failed', 'Cancelled', 'Skipped']
const nameOf = (status: ChainJob['status']) =>
  typeof status === 'number' ? (STATUS_NAMES[status] ?? String(status)) : String(status ?? '')

/** The jobs from the first one of the chain down to the job with this id, or null when it is not in the items. */
export function findPath<T extends ChainJob>(items: T[] | null | undefined, id: string | null): T[] | null {
  if (!items || !id) return null
  for (const item of items) {
    if (item.id === id) return [item]
    const below = findPath((item.children ?? []) as T[], id)
    if (below) return [item, ...below]
  }
  return null
}

const conditionOf = (job: ChainJob) => {
  const value = job.runCondition ?? job.batchRunCondition
  return value === null || value === undefined || value === '' ? null : Number(value)
}

/** When a chain job runs, said against its parent. */
export function conditionSentence(value: number | null, parent: string): string {
  switch (value) {
    case 0:
      return `Runs when ${parent} succeeds`
    case 1:
      return `Runs when ${parent} fails`
    case 2:
      return `Runs when ${parent} is cancelled`
    case 3:
      return `Runs when ${parent} fails or is cancelled`
    case 4:
      return `Runs when ${parent} ends, whatever the outcome`
    case 5:
      return `Runs alongside ${parent}, as soon as it starts`
    default:
      return `Runs after ${parent}`
  }
}

const ENDED = ['Done', 'DueDone', 'Failed', 'Cancelled', 'Skipped']
const OUTCOME: Record<string, string> = {
  Done: 'succeeded',
  DueDone: 'succeeded',
  Failed: 'failed',
  Cancelled: 'was cancelled',
  Skipped: 'was skipped',
}

function noteFor(job: ChainJob, parent: ChainJob | null): string | null {
  const status = nameOf(job.status)
  if (!parent) return null
  const parentStatus = nameOf(parent.status)
  if (status === 'Skipped') {
    // Said from the parent's outcome: the stored reason names an internal rule ("RunCondition did not match").
    if (ENDED.includes(parentStatus)) return `Did not run: ${parent.function} ${OUTCOME[parentStatus]}.`
    return job.skippedReason || 'Did not run.'
  }
  if (status === 'Idle' && !ENDED.includes(parentStatus) && conditionOf(job) !== 5) {
    return `Waits for ${parent.function} to end.`
  }
  return null
}

/** The rows of the chain that holds the job with this id, first job first, depth first. */
export function chainRows(root: ChainJob | null, currentId: string | null): ChainRow[] {
  if (!root) return []
  const path = findPath([root], currentId) ?? []
  const ancestors = new Set(path.slice(0, -1).map((j) => j.id))
  const rows: ChainRow[] = []
  const walk = (job: ChainJob, parent: ChainJob | null, depth: number, underCurrent: boolean, last: boolean) => {
    const relation: Relation =
      job.id === currentId ? 'current' : ancestors.has(job.id) ? 'before' : underCurrent ? 'after' : 'side'
    rows.push({
      job,
      depth,
      relation,
      condition: parent ? conditionSentence(conditionOf(job), parent.function) : null,
      note: noteFor(job, parent),
      last,
    })
    const children = job.children ?? []
    children.forEach((child, i) =>
      walk(child, job, depth + 1, underCurrent || job.id === currentId, i === children.length - 1),
    )
  }
  walk(root, null, 0, false, true)
  return rows
}

/** "Step 2 of 4" for the open job: its depth in the chain and the number of jobs in it. */
export function chainPosition(rows: ChainRow[]): { step: number; total: number; before: number; after: number } | null {
  const current = rows.find((r) => r.relation === 'current')
  if (!current || rows.length < 2) return null
  return {
    step: current.depth + 1,
    total: rows.length,
    before: rows.filter((r) => r.relation === 'before').length,
    after: rows.filter((r) => r.relation === 'after').length,
  }
}
