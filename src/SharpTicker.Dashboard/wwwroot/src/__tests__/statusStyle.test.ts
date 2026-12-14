import { describe, expect, it } from 'vitest'
import { RUN_STATUS_FILTERS, STATUS_COLORS, statusColor, statusIcon, statusLook, statusWord } from '@/utilities/statusStyle'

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

  it('gives one word, colour and icon for a status, by name or by number', () => {
    expect(statusWord('InProgress')).toBe('Running')
    expect(statusWord(2)).toBe('Running')
    expect(statusWord('2')).toBe('Running')
    expect(statusWord(0)).toBe('Planned')
    expect(statusWord('DueDone')).toBe('Done late')
    expect(statusColor(5)).toBe(STATUS_COLORS.Failed)
    expect(statusColor('Failed')).toBe(STATUS_COLORS.Failed)
    expect(statusIcon('Skipped')).toBe('mdi-debug-step-over')
  })

  it('shows an unknown status as it came, in grey', () => {
    expect(statusWord('Paused')).toBe('Paused')
    expect(statusWord(42)).toBe('42')
    expect(statusWord(null)).toBe('')
    expect(statusColor('Paused')).toBe('#9e9e9e')
  })
})
