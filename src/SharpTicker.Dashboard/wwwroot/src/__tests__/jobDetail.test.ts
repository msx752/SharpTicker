import { describe, expect, it } from 'vitest'
import {
  attemptText,
  nameParts,
  columnsBesidePanel,
  exceptionParts,
  findJob,
  jobIdFromQuery,
  queryWithJob,
  queryWithStatus,
  statusFromQuery,
} from '@/utilities/jobDetail'
import type { GetTimeTickerResponse } from '@/http/services/types/timeTickerService.types'

const job = (id: string, children: GetTimeTickerResponse[] = []) =>
  ({ id, function: `Fn.${id}`, children }) as unknown as GetTimeTickerResponse

describe('findJob', () => {
  const rows = [job('a', [job('a1', [job('a1x')]), job('a2')]), job('b')]

  it('finds a job at the top of its chain, with no parent', () => {
    expect(findJob(rows, 'b')).toEqual({ job: rows[1], parent: null })
  })

  it('finds a chain job at any depth, with the job above it', () => {
    const found = findJob(rows, 'a1x')
    expect(found?.job.id).toBe('a1x')
    expect(found?.parent?.id).toBe('a1')
  })

  it('returns null for an id that is not on the page, an empty id, or no rows', () => {
    expect(findJob(rows, 'zzz')).toBeNull()
    expect(findJob(rows, '')).toBeNull()
    expect(findJob(null, 'a')).toBeNull()
  })
})

describe('jobIdFromQuery', () => {
  it('reads one id, the first of several, and trims it', () => {
    expect(jobIdFromQuery('abc')).toBe('abc')
    expect(jobIdFromQuery(['x', 'y'])).toBe('x')
    expect(jobIdFromQuery('  abc ')).toBe('abc')
  })

  it('returns null when there is no usable id', () => {
    expect(jobIdFromQuery(undefined)).toBeNull()
    expect(jobIdFromQuery('')).toBeNull()
    expect(jobIdFromQuery('   ')).toBeNull()
    expect(jobIdFromQuery(5)).toBeNull()
  })
})

describe('queryWithJob', () => {
  it('sets the id and keeps the other parameters', () => {
    expect(queryWithJob({ page: '2' }, 'abc')).toEqual({ page: '2', id: 'abc' })
  })

  it('removes the id and keeps the other parameters', () => {
    expect(queryWithJob({ page: '2', id: 'abc' }, null)).toEqual({ page: '2' })
  })

  it('does not change the query it is given', () => {
    const query = { id: 'abc' }
    queryWithJob(query, null)
    expect(query).toEqual({ id: 'abc' })
  })
})

describe('attemptText', () => {
  it('shows the attempt as the list does', () => {
    expect(attemptText({ retries: 3, retryCount: 1 })).toBe('Attempt 1/3')
    expect(attemptText({ retries: '2', retryCount: 0 })).toBe('Attempt 0/2')
  })

  it('says when no retries are configured', () => {
    expect(attemptText({ retries: 0, retryCount: 0 })).toBe('No retries')
  })
})

describe('columnsBesidePanel', () => {
  const headers = ['selection', 'function', 'status', 'RequestType', 'description', 'executionTimeFormatted', 'executedAt',
    'durationText', 'lockHolder', 'retryIntervals', 'actions', 'treeMarker'].map((key) => ({ key }))

  it('keeps every column while the panel is closed or over the list', () => {
    expect(columnsBesidePanel(headers, false)).toEqual(headers)
  })

  it('leaves out the columns the panel shows while it sits beside the list', () => {
    expect(columnsBesidePanel(headers, true).map((h) => h.key)).toEqual([
      'selection', 'function', 'status', 'description', 'executionTimeFormatted', 'actions', 'treeMarker',
    ])
  })
})

describe('exceptionParts', () => {
  it('reads the JSON the scheduler stores', () => {
    expect(exceptionParts('{"Message":"SMTP refused","StackTrace":"at Mail.Send() in Mail.cs:line 12"}')).toEqual({
      message: 'SMTP refused',
      stackTrace: 'at Mail.Send() in Mail.cs:line 12',
    })
  })

  it('has no stack trace when the JSON has none or an empty one', () => {
    expect(exceptionParts('{"Message":"Boom","StackTrace":""}')).toEqual({ message: 'Boom', stackTrace: null })
    expect(exceptionParts('{"message":"boom"}')).toEqual({ message: 'boom', stackTrace: null })
  })

  it('keeps plain text and a JSON string as the message', () => {
    expect(exceptionParts('Timeout after 30 s')).toEqual({ message: 'Timeout after 30 s', stackTrace: null })
    expect(exceptionParts('"quoted"')).toEqual({ message: 'quoted', stackTrace: null })
  })

  it('keeps JSON without a message as text, and returns null for nothing', () => {
    expect(exceptionParts('{"Code":5}')).toEqual({ message: '{"Code":5}', stackTrace: null })
    expect(exceptionParts('')).toBeNull()
    expect(exceptionParts(null)).toBeNull()
  })
})

describe('statusFromQuery and queryWithStatus', () => {
  it('reads a known status and ignores anything else', () => {
    expect(statusFromQuery('Failed')).toBe('Failed')
    expect(statusFromQuery(['Skipped', 'Done'])).toBe('Skipped')
    expect(statusFromQuery('failed')).toBeNull()
    expect(statusFromQuery('<b>')).toBeNull()
    expect(statusFromQuery(undefined)).toBeNull()
  })

  it('sets or removes the status and keeps the rest', () => {
    const query = { id: 'a', status: 'Failed' }
    expect(queryWithStatus(query, 'Done')).toEqual({ id: 'a', status: 'Done' })
    expect(queryWithStatus(query, null)).toEqual({ id: 'a' })
    expect(query).toEqual({ id: 'a', status: 'Failed' })
  })
})

describe('nameParts', () => {
  it('cuts a name after each dot and keeps every character', () => {
    expect(nameParts('Billing.SendInvoice')).toEqual(['Billing.', 'SendInvoice'])
    expect(nameParts('A.B.C')).toEqual(['A.', 'B.', 'C'])
    expect(nameParts('Plain')).toEqual(['Plain'])
    expect(nameParts('Ends.')).toEqual(['Ends.'])
    expect(nameParts(null)).toEqual([])
  })
})
