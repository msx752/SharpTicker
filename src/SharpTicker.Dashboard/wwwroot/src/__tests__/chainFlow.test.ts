import { describe, expect, it } from 'vitest'
import { chainPosition, chainRows, conditionSentence, findPath, type ChainJob } from '@/utilities/chainFlow'

const tree: ChainJob = {
  id: 'invoice',
  function: 'Billing.SendInvoice',
  status: 'Failed',
  children: [
    { id: 'archive', function: 'Billing.ArchivePdfs', status: 'Skipped', runCondition: 0 },
    {
      id: 'notify',
      function: 'Notify.Customer',
      status: 'Done',
      runCondition: 1,
      children: [{ id: 'log', function: 'Audit.Log', status: 'Idle', runCondition: 4 }],
    },
  ],
}

describe('findPath', () => {
  it('returns the jobs from the first one down to the job', () => {
    expect(findPath([tree], 'log')!.map((j) => j.id)).toEqual(['invoice', 'notify', 'log'])
    expect(findPath([tree], 'invoice')!.map((j) => j.id)).toEqual(['invoice'])
    expect(findPath([tree], 'nope')).toBeNull()
    expect(findPath(null, 'log')).toBeNull()
  })
})

describe('conditionSentence', () => {
  it('says each condition against the parent', () => {
    expect([0, 1, 2, 3, 4, 5, null].map((v) => conditionSentence(v, 'A'))).toEqual([
      'Runs when A succeeds',
      'Runs when A fails',
      'Runs when A is cancelled',
      'Runs when A fails or is cancelled',
      'Runs when A ends, whatever the outcome',
      'Runs alongside A, as soon as it starts',
      'Runs after A',
    ])
  })
})

describe('chainRows', () => {
  it('marks the jobs before and after the open one, and the side branches', () => {
    const rows = chainRows(tree, 'notify')
    expect(rows.map((r) => [r.job.id, r.depth, r.relation])).toEqual([
      ['invoice', 0, 'before'],
      ['archive', 1, 'side'],
      ['notify', 1, 'current'],
      ['log', 2, 'after'],
    ])
  })

  it('treats On Success 0 as a condition, not as none', () => {
    const archive = chainRows(tree, 'archive').find((r) => r.job.id === 'archive')!
    expect(archive.condition).toBe('Runs when Billing.SendInvoice succeeds')
  })

  it('explains a skipped step from its parent, and uses the stored reason only when the parent has not ended', () => {
    const stored = { ...tree.children![0], skippedReason: 'Rule RunCondition did not match!' }
    expect(chainRows({ ...tree, children: [stored] }, 'archive')[1].note).toBe('Did not run: Billing.SendInvoice failed.')
    expect(chainRows({ ...tree, status: 'InProgress', children: [stored] }, 'archive')[1].note).toBe(
      'Rule RunCondition did not match!',
    )
  })

  it('says a planned step waits while its parent has not ended, but not for a parallel one', () => {
    const running: ChainJob = {
      id: 'p',
      function: 'P',
      status: 'InProgress',
      children: [
        { id: 'a', function: 'A', status: 'Idle', runCondition: 0 },
        { id: 'b', function: 'B', status: 'Idle', runCondition: 5 },
      ],
    }
    const rows = chainRows(running, 'p')
    expect(rows[1].note).toBe('Waits for P to end.')
    expect(rows[2].note).toBeNull()
  })

  it('reads numeric statuses', () => {
    const numeric: ChainJob = { id: 'p', function: 'P', status: 5, children: [{ id: 'c', function: 'C', status: 7, runCondition: 0 }] }
    expect(chainRows(numeric, 'c')[1].note).toBe('Did not run: P failed.')
  })

  it('is empty without a chain', () => {
    expect(chainRows(null, 'x')).toEqual([])
  })
})

describe('chainPosition', () => {
  it('gives the step, the size and the counts before and after', () => {
    expect(chainPosition(chainRows(tree, 'notify'))).toEqual({ step: 2, total: 4, before: 1, after: 1 })
  })

  it('is null for a job without a chain', () => {
    expect(chainPosition(chainRows({ id: 'x', function: 'X' }, 'x'))).toBeNull()
  })
})
