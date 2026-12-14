/**
 * How a ticker status looks in the dashboard's newer views (the panels, the home page): one colour, one icon and one
 * word per status, so the same status reads the same everywhere.
 */
import { statusName, type StatusName } from '@/utilities/overview'

export const STATUS_COLORS: Record<StatusName, string> = {
  Idle: '#9e9e9e',
  Queued: '#26c6da',
  InProgress: '#64b5f6',
  Done: '#66bb6a',
  DueDone: '#2e7d32',
  Failed: '#ef5350',
  Cancelled: '#ffb74d',
  Skipped: '#ba68c8',
}

export const STATUS_ICONS: Record<StatusName, string> = {
  Idle: 'mdi-clock-outline',
  Queued: 'mdi-timer-sand',
  InProgress: 'mdi-progress-clock',
  Done: 'mdi-check-circle',
  DueDone: 'mdi-check-circle-outline',
  Failed: 'mdi-close-circle',
  Cancelled: 'mdi-cancel',
  Skipped: 'mdi-debug-step-over',
}

/** The word shown for a status: a job that has not run yet is "Planned", a running one "Running". */
export const STATUS_WORDS: Record<StatusName, string> = {
  Idle: 'Planned',
  Queued: 'Queued',
  InProgress: 'Running',
  Done: 'Done',
  DueDone: 'Done late',
  Failed: 'Failed',
  Cancelled: 'Cancelled',
  Skipped: 'Skipped',
}

/** A done job with a job below it that failed or was cancelled: the lists mark it apart from a plain "Done". */
export const PARTLY_DONE = { word: 'Partly done', color: '#ffb300', icon: 'mdi-alert-circle-check-outline' }

/** The word for a status given as its name or its number; an unknown value is shown as it came. */
export function statusWord(value: number | string | null | undefined): string {
  const name = statusName(value)
  return name ? STATUS_WORDS[name] : value == null ? '' : String(value)
}

/** The colour for a status given as its name or its number; grey for an unknown value. */
export function statusColor(value: number | string | null | undefined): string {
  const name = statusName(value)
  return name ? STATUS_COLORS[name] : '#9e9e9e'
}

/** The icon for a status given as its name or its number. */
export function statusIcon(value: number | string | null | undefined): string {
  const name = statusName(value)
  return name ? STATUS_ICONS[name] : 'mdi-help-circle-outline'
}

/** Colour, icon and word of a status given as its name or its number; null for an unknown value. */
export function statusLook(value: number | string | null | undefined) {
  const name = statusName(value)
  if (!name) return null
  return { name, color: STATUS_COLORS[name], icon: STATUS_ICONS[name], word: STATUS_WORDS[name] }
}

/** The statuses a list of runs can be filtered by, in the order a reader looks for them. */
export const RUN_STATUS_FILTERS: StatusName[] = ['Failed', 'Done', 'DueDone', 'InProgress', 'Queued', 'Idle', 'Skipped', 'Cancelled']
