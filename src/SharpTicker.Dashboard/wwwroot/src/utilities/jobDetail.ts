import type { GetTimeTickerResponse } from '@/http/services/types/timeTickerService.types'

/** A job of the list and the chain job above it (null for a job at the top of its chain). */
export interface FoundJob {
  job: GetTimeTickerResponse
  parent: GetTimeTickerResponse | null
}

/**
 * Finds a job by id in the rows of the list, chain jobs included at any depth. The detail panel reads the job from
 * the rows on screen, so a live update of the list also updates the panel.
 */
export function findJob(items: GetTimeTickerResponse[] | null | undefined, id: string | null | undefined): FoundJob | null {
  if (!items || !id) return null
  const walk = (rows: GetTimeTickerResponse[], parent: GetTimeTickerResponse | null): FoundJob | null => {
    for (const row of rows) {
      if (row.id === id) return { job: row, parent }
      if (row.children?.length) {
        const found = walk(row.children, row)
        if (found) return found
      }
    }
    return null
  }
  return walk(items, null)
}

/** The id of the job to show, from the `id` query parameter of the page address; null when there is none. */
export function jobIdFromQuery(value: unknown): string | null {
  const first = Array.isArray(value) ? value[0] : value
  return typeof first === 'string' && first.trim() !== '' ? first.trim() : null
}

/** The query of the page address with the job id set, or removed when id is null. Other parameters stay. */
export function queryWithJob<Q extends Record<string, unknown>>(query: Q, id: string | null): Q {
  const next: Record<string, unknown> = { ...query }
  if (id) next.id = id
  else delete next.id
  return next as Q
}

/** The attempts of a job as the list shows them ("Attempt 1/3"), or "No retries" when none are configured. */
export function attemptText(job: Pick<GetTimeTickerResponse, 'retries' | 'retryCount'>): string {
  const retries = Number(job.retries) || 0
  if (retries <= 0) return 'No retries'
  return `Attempt ${job.retryCount || 0}/${retries}`
}

/** From this window width the detail panel sits beside the list; below it, it opens over the list. */
export const PANEL_BESIDE_LIST_MIN_WIDTH = 1280

/**
 * Columns the list leaves out while the detail panel sits beside it: the panel shows them for the open job, and with
 * them the list does not fit next to the panel (the cells break a word per letter).
 */
export const COLUMNS_SHOWN_IN_PANEL = ['RequestType', 'executedAt', 'durationText', 'lockHolder', 'retryIntervals']

/** The columns of the list, without those the panel shows when it sits beside the list. */
export function columnsBesidePanel<H extends { key: string }>(headers: H[], panelBesideList: boolean): H[] {
  return panelBesideList ? headers.filter((h) => !COLUMNS_SHOWN_IN_PANEL.includes(h.key)) : headers
}

/**
 * The error of a job as the server stores it: JSON with Message and StackTrace (the scheduler writes it that way), or
 * plain text from older rows and other writers. Read the same way as the exception dialog does.
 */
export function exceptionParts(text: string | null | undefined): { message: string; stackTrace: string | null } | null {
  if (!text) return null
  try {
    const parsed: unknown = JSON.parse(text)
    if (typeof parsed === 'string') return { message: parsed, stackTrace: null }
    if (parsed && typeof parsed === 'object') {
      const o = parsed as Record<string, unknown>
      const message = o.Message ?? o.message
      if (typeof message === 'string') {
        const trace = o.StackTrace ?? o.StackTraceString ?? o.stackTrace ?? o.stack
        return { message, stackTrace: typeof trace === 'string' && trace.trim() !== '' ? trace : null }
      }
    }
  } catch {
    // not JSON: plain text
  }
  return { message: text, stackTrace: null }
}

/** The statuses the time ticker list can be filtered to, as the server names them. */
export const LIST_STATUS_FILTERS = ['Idle', 'Queued', 'InProgress', 'Done', 'DueDone', 'Failed', 'Cancelled', 'Skipped'] as const

/** The status filter in the page address (?status=), or null when it is missing or not one the list knows. */
export function statusFromQuery(value: unknown): string | null {
  const status = jobIdFromQuery(value)
  return status && (LIST_STATUS_FILTERS as readonly string[]).includes(status) ? status : null
}

/** The page address with the status filter set, or removed when there is none; the other values are kept. */
export function queryWithStatus<Q extends Record<string, unknown>>(query: Q, status: string | null): Q {
  const next: Record<string, unknown> = { ...query }
  if (status) next.status = status
  else delete next.status
  return next as Q
}

/**
 * A function name cut after each dot ("Billing." "SendInvoice"), so a list can let it wrap between its parts
 * (with <wbr>) and never inside a word.
 */
export function nameParts(name: string | null | undefined): string[] {
  return (name ?? '').split(/(?<=\.)/).filter((part) => part !== '')
}
