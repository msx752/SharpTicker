import { describe, expect, it } from 'vitest'
import { isWindowSet, localToIso, queryWithWindow, shortWindowText, windowFromQuery, windowRange, windowText } from '@/utilities/timeWindow'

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

describe('the window in the page address', () => {
  it('reads a ready range and ignores anything else', () => {
    expect(windowFromQuery('last24h')).toEqual({ key: 'last24h' })
    expect(windowFromQuery('custom')).toEqual({ key: 'any' })
    expect(windowFromQuery('yesterday')).toEqual({ key: 'any' })
    expect(windowFromQuery(['last24h'])).toEqual({ key: 'any' })
    expect(windowFromQuery(undefined)).toEqual({ key: 'any' })
  })

  it('writes a ready range and removes any time or a custom range, keeping the other values', () => {
    expect(queryWithWindow({ status: 'Failed' }, { key: 'last7d' })).toEqual({ status: 'Failed', window: 'last7d' })
    expect(queryWithWindow({ status: 'Failed', window: 'last7d' }, { key: 'any' })).toEqual({ status: 'Failed' })
    expect(queryWithWindow({ window: 'last7d' }, { key: 'custom', from: '2026-12-14T09:30' })).toEqual({})
  })
})

describe('shortWindowText', () => {
  it('shows a custom window briefly', () => {
    expect(shortWindowText({ key: 'custom', from: '2026-12-14T09:30', to: '2026-12-14T18:00' })).toBe('14/12 09:30 – 14/12 18:00')
    expect(shortWindowText({ key: 'custom', from: '2026-12-14T09:30' })).toBe('From 14/12 09:30')
    expect(shortWindowText({ key: 'custom', to: '2026-12-14T18:00' })).toBe('Until 14/12 18:00')
    expect(shortWindowText({ key: 'custom' })).toBe('Custom range')
  })
})
