import { useBaseHttpService } from '../base/baseHttpService'
import type { CronSummary, RawCron, RawJob, RawOccurrence } from '@/utilities/overview'

/**
 * The answers the home page reads, as the server sends them (UTC times, numeric statuses): the other services format
 * dates into text, which the timeline cannot place. One service instance per request, because an instance cancels its
 * previous request when it sends the next one.
 */
const get = <T extends object>(url: string, paramData?: Record<string, unknown>) =>
  useBaseHttpService<object, T>('single').sendAsync('GET', url, { paramData, suppressAlert: true }) as Promise<T>

interface Page<T> {
  items: T[]
  totalCount: number
}

/** How many time tickers the timeline reads: the latest by planned time, chain jobs included. */
export const TIMELINE_JOBS = 200
/** How many crons the timeline reads past runs for, and how many runs of each. */
export const TIMELINE_CRONS = 20
export const TIMELINE_RUNS_PER_CRON = 50

/** The latest time tickers; from, when given (UTC ISO), keeps only those planned from then on. */
const timeTickers = async (pageSize: number, status?: string, from?: string) => {
  const page = await get<Page<RawJob>>('time-tickers/paginated', {
    pageNumber: 1,
    pageSize,
    ...(status ? { status } : {}),
    ...(from ? { from } : {}),
  })
  return { total: page?.totalCount ?? 0, items: page?.items ?? [] }
}

const crons = async () => {
  const list = (await get<RawCron[]>('cron-tickers')) as unknown as RawCron[]
  return Array.isArray(list) ? list : []
}

/** The run summary of the given crons, 200 ids per request (the most the server reads). */
const cronSummaries = async (ids: string[]) => {
  const all: CronSummary[] = []
  for (let i = 0; i < ids.length; i += 200) {
    const part = (await get<CronSummary[]>('cron-tickers/run-summary', { ids: ids.slice(i, i + 200).join(',') })) as unknown as CronSummary[]
    if (Array.isArray(part)) all.push(...part)
  }
  return all
}

const cronRuns = async (cronId: string, pageSize: number) => {
  const page = await get<Page<RawOccurrence>>(`cron-ticker-occurrences/${encodeURIComponent(cronId)}/paginated`, { pageNumber: 1, pageSize })
  return page?.items ?? []
}

export const overviewService = { timeTickers, crons, cronSummaries, cronRuns }
