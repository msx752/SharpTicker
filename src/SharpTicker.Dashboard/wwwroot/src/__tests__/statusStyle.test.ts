import { describe, expect, it } from 'vitest'
import { RUN_STATUS_FILTERS, statusLook } from '@/utilities/statusStyle'

describe('statusLook', () => {
  it('reads a status by name or by number and names it for the reader', () => {
    expect(statusLook('Failed')).toMatchObject({ name: 'Failed', word: 'Failed', icon: 'mdi-close-circle' })
    expect(statusLook(2)).toMatchObject({ name: 'InProgress', word: 'Running' })
    expect(statusLook(0)).toMatchObject({ name: 'Idle', word: 'Planned' })
  })

  it('is null for an unknown status', () => {
    expect(statusLook('Nope')).toBeNull()
    expect(statusLook(null)).toBeNull()
  })

  it('offers every status as a run filter', () => {
    expect([...RUN_STATUS_FILTERS].sort()).toEqual(['Cancelled', 'Done', 'DueDone', 'Failed', 'Idle', 'InProgress', 'Queued', 'Skipped'])
  })
})
