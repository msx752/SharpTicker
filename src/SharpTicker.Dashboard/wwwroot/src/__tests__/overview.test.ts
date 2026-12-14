import { describe, expect, it } from 'vitest'
import {
  attentionRows,
  flattenJobs,
  laneOf,
  nodeRows,
  statusName,
  timelineMarks,
  timelineRuns,
  toMs,
  type RawJob,
  type StatusName,
  sentence,
  rangeText,
  tickText,
  attentionSummary,
  splitNodes,
  KIND_ROWS,
  ATTENTION_HOURS,
} from '@/utilities/overview'

const now = Date.parse('2026-12-14T12:00:00Z')
const iso = (minutesFromNow: number) => new Date(now + minutesFromNow * 60_000).toISOString()
const job = (over: Partial<RawJob> & { id: string }): RawJob => ({ function: 'Orders.Process', status: 3, ...over })

describe('timeline ranges', () => {
  it('names each reach in words', () => {
    expect(rangeText(1)).toBe('1 hour')
    expect(rangeText(24)).toBe('24 hours')
    expect(rangeText(168)).toBe('7 days')
    expect(rangeText(720)).toBe('30 days')
  })

  it('labels the axis by time within a day, by day and time across a day, by day across a week', () => {
    const f = '14/12/2026 15:24:00'
    expect(tickText(f, 12)).toBe('15:24')
    expect(tickText(f, 24)).toBe('14/12 15:24')
    expect(tickText(f, 168)).toBe('14/12')
    expect(tickText(f, 720)).toBe('14/12')
  })
})

describe('sentence', () => {
  it('ends a message with a full stop unless it has an end mark', () => {
    expect(sentence('Warehouse API did not answer in 30 s')).toBe('Warehouse API did not answer in 30 s.')
    expect(sentence('Done!')).toBe('Done!')
    expect(sentence(null)).toBe('')
  })
})

describe('statusName and toMs', () => {
  it('reads numbers, names and numeric text', () => {
    expect(statusName(5)).toBe('Failed')
    expect(statusName('Skipped')).toBe('Skipped')
    expect(statusName('2')).toBe('InProgress')
    expect(statusName(99)).toBeNull()
    expect(statusName('nope')).toBeNull()
    expect(statusName(null)).toBeNull()
  })

  it('treats a time without a zone as UTC and the empty date as missing', () => {
    expect(toMs('2026-12-14T12:00:00')).toBe(now)
    expect(toMs('2026-12-14T12:00:00Z')).toBe(now)
    expect(toMs('2026-12-14T15:00:00+03:00')).toBe(now)
    expect(toMs('0001-01-01T00:00:00')).toBeNull()
    expect(toMs('')).toBeNull()
    expect(toMs('not a date')).toBeNull()
  })
})

describe('flattenJobs', () => {
  it('lists chain jobs after their parent with the parent id', () => {
    const flat = flattenJobs([job({ id: 'p', children: [job({ id: 'c', children: [job({ id: 'g' })] })] })])
    expect(flat.map((j) => [j.id, j.parentId])).toEqual([
      ['p', null],
      ['c', 'p'],
      ['g', 'c'],
    ])
  })
})

describe('attentionRows', () => {
  const failed = job({
    id: 'f1',
    function: 'Billing.SendInvoice',
    description: 'INV-1',
    status: 5,
    retries: 2,
    retryCount: 2,
    executedAt: iso(-38),
    lockHolder: 'web-02',
    exceptionMessage: '{"Message":"SMTP refused","StackTrace":"at X"}',
    children: [job({ id: 'c1', function: 'Billing.ArchivePdfs', status: 7 }), job({ id: 'c2', function: 'Notify', status: 3 })],
  })

  it('is empty when nothing is wrong', () => {
    expect(attentionRows({ now })).toEqual([])
  })

  it('names a failed job with its attempts, node, error and link', () => {
    const [row] = attentionRows({ now, failed: { total: 1, items: [failed] } })
    expect(row.what).toBe('Billing.SendInvoice (INV-1) failed after 3 attempts')
    expect(row.detail).toBe('38m ago on web-02. SMTP refused')
    expect(row.action).toEqual({ text: 'Open the job', to: '/time-tickers?status=Failed&id=f1' })
  })

  it('says which chain jobs were skipped because the parent failed', () => {
    const rows = attentionRows({ now, failed: { total: 1, items: [failed] } })
    const skipped = rows.find((r) => r.key === 'skipped-f1')!
    expect(skipped.what).toBe('1 chain job was skipped')
    expect(skipped.detail).toBe('Billing.ArchivePdfs runs only when Billing.SendInvoice succeeds; it failed.')
  })

  it('shows three failed jobs and counts the rest', () => {
    const items = ['a', 'b', 'c', 'd'].map((id) => job({ id, status: 5 }))
    const rows = attentionRows({ now, failed: { total: 9, items } })
    expect(rows.filter((r) => r.key.startsWith('failed-') && r.key !== 'failed-more')).toHaveLength(3)
    expect(rows.find((r) => r.key === 'failed-more')!.what).toBe('6 more time tickers failed')
  })

  it('reports a cron whose last run failed, with its error and next run', () => {
    const [row] = attentionRows({
      now,
      failedCrons: [
        {
          cron: { id: 'k', function: 'Sync.Inventory' },
          summary: { id: 'k', lastRun: iso(-2), nextRun: iso(1), lastStatus: 5, lastOccurrenceId: 'o' },
          occurrence: { id: 'o', status: 5, executionTime: iso(-2), lockHolder: 'web-01', exceptionMessage: 'Timeout' },
        },
      ],
    })
    expect(row.what).toBe('Sync.Inventory failed on its last run')
    expect(row.detail).toBe('2m ago on web-01. Timeout. Next run in 1m.')
    expect(row.action!.to).toBe('/cron-tickers?id=k')
  })

  it('calls out a run still going long after its planned time, and not a short one', () => {
    const rows = attentionRows({
      now,
      running: [job({ id: 'r1', function: 'Search.Reindex', status: 2, executionTime: iso(-13), lockHolder: 'w1' }), job({ id: 'r2', status: 2, executionTime: iso(-2) })],
    })
    expect(rows.map((r) => r.key)).toEqual(['long-r1'])
    expect(rows[0].what).toBe('Search.Reindex is still running 13 min after its planned time')
  })

  it('reports nodes without heartbeat only when that is known', () => {
    expect(attentionRows({ now, lockHolders: [{ item1: 'a', item2: 1, hasHeartbeat: null }] })).toEqual([])
    const [row] = attentionRows({ now, lockHolders: [{ item1: 'old', item2: 1, hasHeartbeat: false, lastLockedAt: iso(-180) }] })
    expect(row.what).toBe('Node old has no heartbeat')
    expect(row.detail.startsWith('Its last lock was 3h ago.')).toBe(true)
  })

  it('puts the scheduler error first', () => {
    const rows = attentionRows({ now, hostError: 'Boom', allWorkersBusy: true, failed: { total: 1, items: [job({ id: 'x', status: 5 })] } })
    expect(rows[0].key).toBe('host')
    expect(rows.at(-1)!.key).toBe('busy')
  })
})

describe('a long attention list', () => {
  const cron = (n: number) => ({
    cron: { id: `k${n}`, function: `Cron.${n}` },
    summary: { id: `k${n}`, lastRun: iso(-2), nextRun: iso(1), lastStatus: 5, lastOccurrenceId: null },
  })
  const silent = (n: number) => ({ item1: `node-${n}`, item2: 1, hasHeartbeat: false, lastLockedAt: iso(-60) })

  it('shows at most KIND_ROWS rows of one kind and counts the rest in one row', () => {
    const rows = attentionRows({ now, failedCrons: [1, 2, 3, 4, 5, 6, 7].map(cron) })
    expect(rows.filter((r) => r.key.startsWith('cron-k'))).toHaveLength(KIND_ROWS)
    const more = rows.find((r) => r.key === 'cron-more')!
    expect(more.what).toBe('4 more crons failed on the last run')
    expect(more.detail).toBe('Cron.4, Cron.5, Cron.6, Cron.7')
    expect(more.action!.to).toBe('/cron-tickers')
  })

  it('caps nodes without heartbeat the same way', () => {
    const rows = attentionRows({ now, lockHolders: [1, 2, 3, 4].map(silent) })
    expect(rows.map((r) => r.key)).toEqual(['node-node-1', 'node-node-2', 'node-node-3', 'node-more'])
    expect(rows[3].what).toBe('1 more node has no heartbeat')
  })

  it('puts errors before warnings', () => {
    const rows = attentionRows({ now, allWorkersBusy: true, failedCrons: [cron(1)] })
    expect(rows.map((r) => r.severity)).toEqual(['error', 'warning'])
  })

  it('counts every problem in the summary, also those past the cap', () => {
    expect(
      attentionSummary({
        now,
        failed: { total: 12, items: [] },
        failedCrons: [1, 2, 3, 4, 5].map(cron),
        lockHolders: [silent(1)],
        allWorkersBusy: true,
      }),
    ).toEqual(['12 failed time tickers', '5 failed crons', '1 node without heartbeat', 'all workers busy'])
    expect(attentionSummary({ now })).toEqual([])
  })
})

describe('the attention look-back', () => {
  const failedCron = (id: string, minutesAgo: number | null) => ({
    cron: { id, function: `Cron.${id}` },
    summary: { id, lastRun: minutesAgo === null ? null : iso(-minutesAgo), nextRun: iso(1), lastStatus: 5, lastOccurrenceId: null },
  })

  it('keeps a cron whose failed last run is inside the look-back and drops an older one', () => {
    const edge = ATTENTION_HOURS * 60
    const rows = attentionRows({ now, failedCrons: [failedCron('new', 30), failedCron('edge', edge), failedCron('old', edge + 1), failedCron('never', null)] })
    expect(rows.map((r) => r.key)).toEqual(['cron-new', 'cron-edge'])
    expect(attentionSummary({ now, failedCrons: [failedCron('old', edge + 1)] })).toEqual([])
  })

  it('links the "more" rows to the list over the same look-back', () => {
    const failed = Array.from({ length: 5 }, (_, i) => job({ id: `f${i}`, status: 5 }))
    const more = attentionRows({ now, failed: { total: 9, items: failed } }).find((r) => r.key === 'failed-more')!
    expect(more.action!.to).toBe('/time-tickers?status=Failed&window=last24h')
  })
})

describe('splitNodes', () => {
  it('keeps this node, running, stopped and silent nodes open, and folds the idle rest', () => {
    const rows = nodeRows({
      now,
      currentNode: 'me',
      running: [job({ id: 'r', status: 2, lockHolder: 'busy' })],
      lockHolders: [
        { item1: 'idle-1', item2: 0, lastLockedAt: iso(-90) },
        { item1: 'busy', item2: 1, lastLockedAt: iso(-1) },
        { item1: 'quiet', item2: 0, hasHeartbeat: false, lastLockedAt: iso(-30) },
        { item1: 'idle-2', item2: 0, lastLockedAt: iso(-200) },
      ],
    })
    const { shown, folded } = splitNodes(rows)
    expect(shown.map((n) => n.name)).toEqual(['me', 'busy', 'quiet'])
    expect(folded.map((n) => n.name)).toEqual(['idle-1', 'idle-2'])
  })
})

describe('timeline', () => {
  it('keeps the runs inside the window and places planned ones at their time', () => {
    const runs = timelineRuns({
      now,
      hours: 12,
      jobs: [
        job({ id: 'done', status: 3, executedAt: iso(-60) }),
        job({ id: 'old', status: 3, executedAt: iso(-13 * 60) }),
        job({ id: 'plan', status: 0, executionTime: iso(120), executedAt: '0001-01-01T00:00:00' }),
        job({ id: 'p', status: 5, executedAt: iso(-30), children: [job({ id: 'kid', status: 7, executedAt: iso(-29) })] }),
      ],
      crons: [{ id: 'k', function: 'Sync' }],
      summaries: [{ id: 'k', nextRun: iso(5), lastRun: null, lastStatus: null, lastOccurrenceId: null }],
      occurrences: { k: [{ id: 'o1', status: 5, executionTime: iso(-10), executedAt: iso(-10) }] },
    })
    expect(runs.map((r) => r.key)).toEqual(['t-done', 't-p', 't-kid', 'o-o1', 'n-k', 't-plan'])
    expect(runs.find((r) => r.key === 'n-k')!.to).toBe('/cron-tickers?id=k')
  })

  it('puts statuses in lanes', () => {
    expect(['Failed', 'Cancelled', 'InProgress', 'Skipped', 'Done', 'DueDone', 'Idle'].map((s) => laneOf(s as never))).toEqual([
      'problem',
      'problem',
      'active',
      'active',
      'done',
      'done',
      'planned',
    ])
  })

  it('joins close runs of one lane into one mark showing the worst, never across now', () => {
    const at = (m: number) => now + m * 60_000
    const marks = timelineMarks(
      [
        { key: 'a', kind: 'time', title: 'a', status: 'Done', at: at(-60), to: '' },
        { key: 'b', kind: 'time', title: 'b', status: 'DueDone', at: at(-58), to: '' },
        { key: 'c', kind: 'time', title: 'c', status: 'Failed', at: at(-1), to: '' },
        { key: 'd', kind: 'time', title: 'd', status: 'Cancelled', at: at(-0.5), to: '' },
        { key: 'e', kind: 'time', title: 'e', status: 'Idle', at: at(1), to: '' },
        { key: 'f', kind: 'time', title: 'f', status: 'Idle', at: at(2), to: '' },
      ],
      now,
      12,
    )
    expect(marks.map((m) => [m.lane, m.status, m.runs.length])).toEqual([
      ['done', 'DueDone', 2],
      ['problem', 'Failed', 2],
      ['planned', 'Idle', 2],
    ])
    expect(marks[1].x).toBeLessThan(50)
    expect(marks[2].x).toBeGreaterThan(50)
  })

  it('draws two marks of one lane at least a mark apart, even on both sides of now', () => {
    const at = (m: number) => now + m * 60_000
    const run = (key: string, status: StatusName, minutes: number) => ({ key, kind: 'time' as const, title: key, status, at: at(minutes), to: '' })
    // A running job just before now and a queued one just after: the same lane, never joined
    const marks = timelineMarks([run('a', 'InProgress', -0.2), run('b', 'Queued', 0.2)], now, 24, 2)
    expect(marks).toHaveLength(2)
    expect(marks[0].lane).toBe(marks[1].lane)
    expect(marks[1].left - marks[0].left).toBeGreaterThanOrEqual(2)
    // The time position is kept; only the drawing moves
    expect(marks[0].x).toBeLessThan(50)
    expect(marks[1].x).toBeGreaterThan(50)
  })

  it('keeps spread marks inside the window', () => {
    const at = (m: number) => now + m * 60_000
    const run = (key: string, status: StatusName, minutes: number) => ({ key, kind: 'time' as const, title: key, status, at: at(minutes), to: '' })
    // A gap of 60 % pushes the second mark past the end, so both move back inside and stay 60 % apart
    const marks = timelineMarks([run('a', 'InProgress', -0.1), run('b', 'Queued', 0.1)], now, 1, 60)
    expect(marks).toHaveLength(2)
    expect(marks[1].left).toBeLessThanOrEqual(100)
    expect(marks[0].left).toBeGreaterThanOrEqual(0)
    expect(marks[1].left - marks[0].left).toBeGreaterThanOrEqual(60 - 1e-9)
  })

  it('draws a lone mark where it ran', () => {
    const marks = timelineMarks([{ key: 'a', kind: 'time', title: 'a', status: 'Done', at: now - 3_600_000, to: '' }], now, 12)
    expect(marks[0].left).toBeCloseTo(marks[0].x, 9)
  })
})

describe('nodeRows', () => {
  it('shows running, idle and stopped nodes and the heartbeat when known', () => {
    const rows = nodeRows({
      now,
      currentNode: 'web-01',
      hostRunning: true,
      lockHolders: [
        { item1: 'web-01', item2: 4, lastLockedAt: iso(-1), hasHeartbeat: true },
        { item1: 'web-02', item2: 2, lastLockedAt: iso(-180), hasHeartbeat: false },
      ],
      running: [job({ id: 'r', status: 2, lockHolder: 'web-01', children: [job({ id: 'rc', status: 2, lockHolder: 'web-01' })] })],
    })
    expect(rows.map((r) => [r.name, r.isThis, r.stateText, r.lastLock, r.heartbeat])).toEqual([
      ['web-01', true, 'Running 2 jobs', '1m ago', 'yes'],
      ['web-02', false, 'Idle: no running job', '3h ago', 'no'],
    ])
  })

  it('adds this node when it never locked a job, and says when it is stopped', () => {
    const rows = nodeRows({ now, currentNode: 'solo', hostRunning: false, lockHolders: [] })
    expect(rows).toEqual([{ name: 'solo', isThis: true, state: 'Stopped', stateText: 'Stopped: runs no new jobs', lastLock: '—', heartbeat: 'unknown' }])
  })
})
