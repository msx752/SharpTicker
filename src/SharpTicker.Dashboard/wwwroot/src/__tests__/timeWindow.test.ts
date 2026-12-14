import { describe, expect, it } from 'vitest'
import { isWindowSet, localToIso, windowRange, windowText } from '@/utilities/timeWindow'

const now = Date.parse('2026-12-14T12:00:00Z')

describe('windowRange', () => {
  it('is open on both sides for any time', () => {
    expect(windowRange({ key: 'any' }, now)).toEqual({})
  })

  it('reaches back from now for the past ranges', () => {
    expect(windowRange({ key: 'last1h' }, now)).toEqual({ from: '2026-12-14T11:00:00.000Z', to: '2026-12-14T12:00:00.000Z' })
    expect(windowRange({ key: 'last7d' }, now).from).toBe('2026-12-07T12:00:00.000Z')
    expect(windowRange({ key: 'last30d' }, now).from).toBe('2026-11-14T12:00:00.000Z')
  })

  it('reaches forward for the planned runs', () => {
    expect(windowRange({ key: 'next24h' }, now)).toEqual({ from: '2026-12-14T12:00:00.000Z', to: '2026-12-15T12:00:00.000Z' })
  })

  it('sends the custom times as UTC and leaves an empty side open', () => {
    const from = '2026-12-14T09:30'
    expect(windowRange({ key: 'custom', from }, now)).toEqual({ from: new Date(from).toISOString(), to: undefined })
    expect(windowRange({ key: 'custom' }, now)).toEqual({ from: undefined, to: undefined })
  })
})

describe('helpers', () => {
  it('reads a datetime-local value, and nothing from a bad one', () => {
    expect(localToIso('')).toBeUndefined()
    expect(localToIso('nope')).toBeUndefined()
    expect(localToIso('2026-12-14T09:30')).toBe(new Date('2026-12-14T09:30').toISOString())
  })

  it('knows whether a window narrows the list', () => {
    expect(isWindowSet({ key: 'any' })).toBe(false)
    expect(isWindowSet({ key: 'custom' })).toBe(false)
    expect(isWindowSet({ key: 'last24h' })).toBe(true)
  })

  it('says the window in words', () => {
    expect(windowText({ key: 'last24h' })).toBe('in the last 24 hours')
    expect(windowText({ key: 'any' })).toBe('')
    expect(windowText({ key: 'custom', from: '2026-12-14T09:30', to: '2026-12-14T10:00' })).toBe('between 2026-12-14 09:30 and 2026-12-14 10:00')
  })
})
