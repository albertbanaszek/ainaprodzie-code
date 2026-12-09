import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api } from '../../api/client.ts'
import type { components, paths } from '../../api/types.gen.ts'

export type ReviewQueuePage = components['schemas']['ReviewQueuePage']
export type ReviewQueueEntry = ReviewQueuePage['items'][number]
export type FailedTriagePage = components['schemas']['FailedTriagePage']
export type FailedTriage = FailedTriagePage['items'][number]
export type TriageCounts = components['schemas']['TriageCounts']

const REVIEW_QUEUE_PATH = '/api/triage/review-queue' satisfies keyof paths
const FAILED_PATH = '/api/triage/failed' satisfies keyof paths
const COUNTS_PATH = '/api/triage/counts' satisfies keyof paths

export const PAGE_SIZE = 10

/** How often the queue, the failed triages and the counts are asked for again while the tab is visible. */
const REFRESH_MS = 30_000

// By the session user, as the other support-only reads are: another account in the same tab never reads this one's cache.
export const triageKeys = {
  all: ['triage'] as const,
  queue: (userId: string, teamId: string | undefined, page: number) =>
    [...triageKeys.all, userId, 'review-queue', teamId, page] as const,
  failed: (userId: string, page: number) => [...triageKeys.all, userId, 'failed', page] as const,
  counts: (userId: string) => [...triageKeys.all, userId, 'counts'] as const,
}

function withQuery(path: string, params: Record<string, string | number | undefined>): string {
  const search = new URLSearchParams()
  for (const [name, value] of Object.entries(params)) {
    if (value !== undefined) search.set(name, String(value))
  }
  return `${path}?${search}`
}

/**
 * One page of the proposals awaiting review, the one that has waited longest first. `teamId` is
 * the proposed team; the page before stays on screen while the next loads.
 */
export function useReviewQueue(
  userId: string,
  filters: { teamId: string | undefined; page: number },
  enabled: boolean,
) {
  return useQuery({
    queryKey: triageKeys.queue(userId, filters.teamId, filters.page),
    enabled,
    refetchInterval: REFRESH_MS,
    queryFn: () =>
      api<ReviewQueuePage>(
        withQuery(REVIEW_QUEUE_PATH, {
          teamId: filters.teamId,
          page: filters.page,
          size: PAGE_SIZE,
        }),
      ),
    placeholderData: keepPreviousData,
  })
}

/** One page of the failed triages, the one that failed last first. */
export function useFailedTriages(userId: string, page: number, enabled: boolean) {
  return useQuery({
    queryKey: triageKeys.failed(userId, page),
    enabled,
    refetchInterval: REFRESH_MS,
    queryFn: () => api<FailedTriagePage>(withQuery(FAILED_PATH, { page, size: PAGE_SIZE })),
    placeholderData: keepPreviousData,
  })
}

/** How many proposals await review and how many triages have failed, over every team. */
export function useTriageCounts(userId: string, enabled: boolean) {
  return useQuery({
    queryKey: triageKeys.counts(userId),
    enabled,
    refetchInterval: REFRESH_MS,
    queryFn: () => api<TriageCounts>(COUNTS_PATH),
  })
}
