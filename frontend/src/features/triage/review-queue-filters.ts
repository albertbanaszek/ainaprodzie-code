import { page, uuid } from '../tickets/ticket-list-filters.ts'

export type ReviewQueueView = 'awaiting' | 'failed'

/**
 * The review queue's view, team filter and page as the URL's query string holds them. The team
 * is the proposed team, `teamId` as the API names it, and `undefined` is every team.
 */
export interface ReviewQueueFilters {
  view: ReviewQueueView
  teamId: string | undefined
  page: number
}

/** How the URL says every team, as the reader's own team is what no `teamId` means. */
export const ALL_TEAMS = 'all'

/**
 * Reads the filters from a URL a reader may have edited by hand: a value the API would refuse is
 * dropped. With no `teamId` the queue opens on the reader's own team (`ownTeamId`), so support
 * staff see the proposals meant for them first; a reader with no team sees every team. A team
 * that is not one of `teamIds`, once those are known, counts as none.
 */
export function parseReviewQueue(
  search: URLSearchParams,
  ownTeamId: string | undefined,
  teamIds: string[] | undefined,
): ReviewQueueFilters {
  const param = search.get('teamId')
  const requested = uuid(param)
  const known = requested !== undefined && (teamIds === undefined || teamIds.includes(requested))
  return {
    view: search.get('view') === 'failed' ? 'failed' : 'awaiting',
    teamId: param === ALL_TEAMS ? undefined : known ? requested : ownTeamId,
    page: page(search.get('page')),
  }
}

/** The query string for the filters; the awaiting view, the reader's own team and the first page leave no parameter. */
export function reviewQueueSearch(
  filters: ReviewQueueFilters,
  ownTeamId: string | undefined,
): URLSearchParams {
  const search = new URLSearchParams()
  if (filters.view === 'failed') search.set('view', 'failed')
  if (filters.teamId !== ownTeamId) search.set('teamId', filters.teamId ?? ALL_TEAMS)
  if (filters.page > 0) search.set('page', String(filters.page))
  return search
}
