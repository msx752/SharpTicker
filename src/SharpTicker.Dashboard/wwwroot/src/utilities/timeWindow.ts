/**
 * A planned-time window for the run lists: a few ready ranges around now, or two times the reader picks. The server
 * takes the window as from (included) and to (not included), in UTC.
 */

export type TimeWindowKey = 'any' | 'last1h' | 'last24h' | 'last7d' | 'last30d' | 'next24h' | 'custom'

export interface TimeWindow {
  key: TimeWindowKey
  /** The reader's own start and end, as a datetime-local input gives them (local time, no zone). */
  from?: string
  to?: string
}

const HOUR = 3_600_000

export const TIME_WINDOWS: { key: TimeWindowKey; title: string }[] = [
  { key: 'any', title: 'Any time' },
  { key: 'last1h', title: 'Last hour' },
  { key: 'last24h', title: 'Last 24 hours' },
  { key: 'last7d', title: 'Last 7 days' },
  { key: 'last30d', title: 'Last 30 days' },
  { key: 'next24h', title: 'Next 24 hours' },
  { key: 'custom', title: 'Custom range' },
]

const PAST_HOURS: Partial<Record<TimeWindowKey, number>> = { last1h: 1, last24h: 24, last7d: 24 * 7, last30d: 24 * 30 }

/** A datetime-local value (local time) as UTC ISO; undefined when empty or not a time. */
export function localToIso(value: string | undefined): string | undefined {
  if (!value) return undefined
  const time = new Date(value).getTime()
  return Number.isNaN(time) ? undefined : new Date(time).toISOString()
}

/** The from and to the server is asked for; an open side is left out. */
export function windowRange(window: TimeWindow, now: number = Date.now()): { from?: string; to?: string } {
  const past = PAST_HOURS[window.key]
  if (past !== undefined) return { from: new Date(now - past * HOUR).toISOString(), to: new Date(now).toISOString() }
  if (window.key === 'next24h') return { from: new Date(now).toISOString(), to: new Date(now + 24 * HOUR).toISOString() }
  if (window.key === 'custom') return { from: localToIso(window.from), to: localToIso(window.to) }
  return {}
}

/** The ready range a page address names (?window=last24h); a custom range or an unknown value is no window. */
export function windowFromQuery(value: unknown): TimeWindow {
  const key = typeof value === 'string' ? value : ''
  return key !== 'custom' && key !== 'any' && TIME_WINDOWS.some((w) => w.key === key) ? { key: key as TimeWindowKey } : { key: 'any' }
}

/** The page address with the window set, or removed when it is none or custom (a custom range is not kept); the other values are kept. */
export function queryWithWindow<Q extends Record<string, unknown>>(query: Q, window: TimeWindow): Q {
  const next: Record<string, unknown> = { ...query }
  if (window.key !== 'any' && window.key !== 'custom') next.window = window.key
  else delete next.window
  return next as Q
}

/** A datetime-local value as "dd/MM HH:mm", the short form the picker shows. */
function shortTime(value: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(value)
  return m ? `${m[3]}/${m[2]} ${m[4]}:${m[5]}` : value
}

/** A custom window in a few words for the picker: "14/12 09:30 – 14/12 18:00", "From 14/12 09:30", "Until …". */
export function shortWindowText(window: TimeWindow): string {
  if (window.from && window.to) return `${shortTime(window.from)} – ${shortTime(window.to)}`
  if (window.from) return `From ${shortTime(window.from)}`
  if (window.to) return `Until ${shortTime(window.to)}`
  return 'Custom range'
}

/** Whether the window narrows the list at all. */
export function isWindowSet(window: TimeWindow): boolean {
  const range = windowRange(window)
  return range.from !== undefined || range.to !== undefined
}

/** The window in words, for an empty list: "in the last 24 hours", "between … and …". */
export function windowText(window: TimeWindow): string {
  if (window.key === 'custom') {
    if (window.from && window.to) return `between ${window.from.replace('T', ' ')} and ${window.to.replace('T', ' ')}`
    if (window.from) return `after ${window.from.replace('T', ' ')}`
    if (window.to) return `before ${window.to.replace('T', ' ')}`
    return ''
  }
  const title = TIME_WINDOWS.find((w) => w.key === window.key)?.title ?? ''
  return window.key === 'any' ? '' : `in the ${title.toLowerCase()}`
}
