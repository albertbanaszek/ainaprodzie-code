import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from '../../i18n/index.ts'
import { jsonResponse, renderRoutes, stubFetch, type FetchCall } from '../../test/harness.tsx'
import { SessionGate } from '../auth/session-gate.tsx'
import { failedTriage, reviewQueueEntry, ticketTriage, triageProposal } from './triage-fixtures.ts'
import { ReviewQueueRoute } from './review-queue-page.tsx'
import type { FailedTriage, ReviewQueueEntry } from './use-review-queue.ts'

const SUPPORT_ID = '00000000-0000-0000-0000-00000000a001'
const COLLEAGUE_ID = '00000000-0000-0000-0000-00000000a002'
const BILLING = '00000000-0000-0000-0000-0000000c0001'
const PROJECTS = '00000000-0000-0000-0000-0000000c0002'

const TEAMS = [
  { id: BILLING, name: 'Billing', description: 'Invoices', member: true, members: [] },
  { id: PROJECTS, name: 'Projects', description: 'Boards', member: false, members: [] },
]

const session = (role: 'USER' | 'SUPPORT') => ({
  id: SUPPORT_ID,
  email: 'jane@example.com',
  displayName: 'Jane Doe',
  roles: [role],
  language: 'en',
})

const problem = (slug: string, status: number, errors?: unknown[]) =>
  jsonResponse({ type: `https://retrofit.app/problems/${slug}`, status, errors }, status)

/** What the server holds: the queue and the failed list, which the stubbed actions change. */
interface World {
  entries: ReviewQueueEntry[]
  failed: FailedTriage[]
}

const second = () =>
  reviewQueueEntry(
    { proposal: triageProposal({ id: '00000000-0000-0000-0000-0000000f0002' }) },
    'RET-1043',
    'Invoice is missing the VAT number',
  )

function renderQueue(
  role: 'USER' | 'SUPPORT',
  options: {
    url?: string
    world?: World
    overrides?: Array<[string, (url: string) => Response]>
  } = {},
) {
  const world = options.world ?? { entries: [reviewQueueEntry()], failed: [] }
  const calls = stubFetch([
    ...(options.overrides ?? []),
    ['/api/auth/session', () => jsonResponse(session(role))],
    [
      '/api/triage/review-queue',
      () => jsonResponse({ items: world.entries, total: world.entries.length }),
    ],
    ['/api/triage/failed', () => jsonResponse({ items: world.failed, total: world.failed.length })],
    [
      '/api/triage/counts',
      () => jsonResponse({ awaitingReview: world.entries.length, failed: world.failed.length }),
    ],
    ['/api/teams', () => jsonResponse(TEAMS)],
  ])
  const router = renderRoutes(
    [
      {
        path: '/review-queue',
        element: (
          <SessionGate>
            <ReviewQueueRoute />
          </SessionGate>
        ),
      },
    ],
    options.url ?? '/review-queue',
  )
  return { calls, router, world }
}

const queueCalls = (calls: FetchCall[]) =>
  calls.filter((call) => call.url.startsWith('/api/triage/review-queue'))
const queueQuery = (calls: FetchCall[]) =>
  new URLSearchParams(queueCalls(calls).at(-1)?.url.split('?')[1])
const failedCalls = (calls: FetchCall[]) =>
  calls.filter((call) => call.url.startsWith('/api/triage/failed'))
const posts = (calls: FetchCall[]) => calls.filter((call) => call.method === 'POST')

const entry = (reference: string) => {
  const element = document.querySelector<HTMLElement>(`li[data-reference="${reference}"]`)
  if (element === null) throw new Error(`No entry for ${reference}`)
  return within(element)
}

const review = (reference: string) =>
  userEvent.click(screen.getByRole('button', { name: `Review ${reference}` }))

const REVIEW_URL = '/api/tickets/RET-1042/triage'

/** The triage after a decision, as the server answers it. */
const completed = (outcome: 'APPROVED' | 'CORRECTED' | 'DISMISSED') =>
  jsonResponse(ticketTriage({ state: 'COMPLETED', outcome }))

describe('ReviewQueuePage', () => {
  afterEach(async () => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    await i18n.changeLanguage('en')
  })

  it('links the triage modes page from its header', async () => {
    renderQueue('SUPPORT')

    const link = await screen.findByRole('link', { name: 'Triage modes' })

    expect(link.getAttribute('href')).toBe('/triage-modes')
  })

  it('says a proposal without a review reason waits because it was made in review mode', async () => {
    renderQueue('SUPPORT', {
      world: {
        entries: [
          reviewQueueEntry({ proposal: triageProposal({ reviewReasons: [], mode: 'REVIEW' }) }),
        ],
        failed: [],
      },
    })

    await screen.findByRole('link', { name: 'RET-1042 Export does not work' })

    expect(
      entry('RET-1042').getByText(
        'Made in review mode: every proposal waits for a person, so this one has no review reason.',
      ),
    ).toBeTruthy()
    expect(entry('RET-1042').queryByText(/clear-cut/)).toBeNull()
  })

  it('lists a proposal with what it would change, why it waits, how long and who took it', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-10-08T10:06:00Z'))
    renderQueue('SUPPORT', {
      world: {
        entries: [reviewQueueEntry({ reviewer: { id: COLLEAGUE_ID, name: 'Tom Lee' } }), second()],
        failed: [],
      },
    })

    const link = await screen.findByRole('link', { name: 'RET-1042 Export does not work' })
    expect(link.getAttribute('href')).toBe('/tickets/RET-1042')

    const first = entry('RET-1042')
    // The ticket holds a bug owned by Projects; the proposal says a question for Billing.
    expect(
      first.getByText('Question').closest('[data-differs]')?.getAttribute('data-differs'),
    ).toBe('true')
    expect(first.getByText('Now: Bug')).toBeTruthy()
    expect(first.getByText('No change')).toBeTruthy()
    expect(first.getByText('Now: Projects')).toBeTruthy()
    const reasons = first.getByRole('list', { name: 'Review reasons' })
    expect(within(reasons).getByText('Ambiguous category')).toBeTruthy()
    expect(within(reasons).getByText('No close match')).toBeTruthy()
    expect(first.getByText('Awaiting review for 2 h 5 min')).toBeTruthy()
    expect(first.getByText('Reviewer: Tom Lee')).toBeTruthy()
    expect(entry('RET-1043').getByText('Nobody has taken it yet')).toBeTruthy()
    // The rationale, the sources and the decisions wait behind Review.
    expect(first.queryByText(/asks how to change the plan/)).toBeNull()
    expect(first.queryByRole('group', { name: 'Review of RET-1042' })).toBeNull()
  })

  it('names a proposal the reader took as theirs', async () => {
    renderQueue('SUPPORT', {
      world: {
        entries: [reviewQueueEntry({ reviewer: { id: SUPPORT_ID, name: 'Jane Doe' } })],
        failed: [],
      },
    })

    await screen.findByRole('link', { name: /RET-1042/ })
    expect(entry('RET-1042').getByText('Reviewer: you')).toBeTruthy()
  })

  it('unfolds the rationale, the sources and the decisions under the row on Review', async () => {
    renderQueue('SUPPORT')
    await screen.findByRole('link', { name: /RET-1042/ })

    const toggle = screen.getByRole('button', { name: 'Review RET-1042' })
    expect(toggle.getAttribute('aria-expanded')).toBe('false')
    await userEvent.click(toggle)

    const opened = entry('RET-1042')
    expect(
      screen.getByRole('button', { name: 'Hide RET-1042' }).getAttribute('aria-expanded'),
    ).toBe('true')
    expect(opened.getByText(/asks how to change the plan/).getAttribute('lang')).toBe('en')
    expect(
      opened.getByRole('link', { name: 'Billing, plans and invoices' }).getAttribute('href'),
    ).toBe('/knowledge/billing-and-plans')
    expect(opened.getByText('The ticket fits more than one category.')).toBeTruthy()
    const decisions = opened.getByRole('group', { name: 'Review of RET-1042' })
    for (const name of ['Approve', 'Correct', 'Dismiss', 'Take']) {
      expect(within(decisions).getByRole('button', { name })).toBeTruthy()
    }

    await userEvent.click(screen.getByRole('button', { name: 'Hide RET-1042' }))
    expect(opened.queryByRole('group', { name: 'Review of RET-1042' })).toBeNull()
  })

  describe('team filter', () => {
    it('opens on the reader’s own team without writing it to the URL', async () => {
      const { calls, router } = renderQueue('SUPPORT')

      await screen.findByRole('link', { name: /RET-1042/ })

      expect(queueQuery(calls).get('teamId')).toBe(BILLING)
      expect(queueQuery(calls).get('size')).toBe('10')
      expect(router.state.location.search).toBe('')
      const select = screen.getByLabelText('Proposed team') as HTMLSelectElement
      expect(select.value).toBe(BILLING)
      expect(
        within(select)
          .getAllByRole('option')
          .map((option) => option.textContent),
      ).toEqual(['All teams', 'My team', 'Projects'])
    })

    it('spells every team as teamId=all, another team by its id, and the own team as nothing', async () => {
      const { calls, router } = renderQueue('SUPPORT')
      await screen.findByRole('link', { name: /RET-1042/ })
      const select = screen.getByLabelText('Proposed team')

      await userEvent.selectOptions(select, 'All teams')
      await waitFor(() => expect(router.state.location.search).toBe('?teamId=all'))
      await waitFor(() => expect(queueQuery(calls).has('teamId')).toBe(false))

      await userEvent.selectOptions(select, 'Projects')
      await waitFor(() => expect(router.state.location.search).toBe(`?teamId=${PROJECTS}`))
      await waitFor(() => expect(queueQuery(calls).get('teamId')).toBe(PROJECTS))

      await userEvent.selectOptions(select, 'My team')
      await waitFor(() => expect(router.state.location.search).toBe(''))
      await waitFor(() => expect(queueQuery(calls).get('teamId')).toBe(BILLING))
    })

    it('asks for every team when the URL says all, and for nothing before the own team is known', async () => {
      const { calls } = renderQueue('SUPPORT', { url: '/review-queue?teamId=all' })

      await screen.findByRole('link', { name: /RET-1042/ })

      expect(queueCalls(calls).every((call) => !call.url.includes('teamId'))).toBe(true)
    })

    it('does not ask for the queue before the teams say which one is the reader’s own', async () => {
      let answerTeams: () => void = () => {}
      const teamsAnswer = new Promise<void>((resolve) => (answerTeams = resolve))
      const calls = stubFetch([
        ['/api/auth/session', () => jsonResponse(session('SUPPORT'))],
        ['/api/triage/counts', () => jsonResponse({ awaitingReview: 0, failed: 0 })],
        ['/api/triage/review-queue', () => jsonResponse({ items: [], total: 0 })],
        ['/api/teams', () => jsonResponse(TEAMS)],
      ])
      const original = globalThis.fetch
      vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) =>
        String(input).includes('/api/teams')
          ? teamsAnswer.then(() => original(input, init))
          : original(input, init),
      )
      renderRoutes(
        [
          {
            path: '/review-queue',
            element: (
              <SessionGate>
                <ReviewQueueRoute />
              </SessionGate>
            ),
          },
        ],
        '/review-queue',
      )

      await screen.findByText('Loading…')
      expect(queueCalls(calls)).toHaveLength(0)
      answerTeams()
      await screen.findByText('Nothing awaits review')
      expect(queueQuery(calls).get('teamId')).toBe(BILLING)
    })

    it('drops what the API would refuse and a team that is not one of the teams', async () => {
      const { calls } = renderQueue('SUPPORT', {
        url: `/review-queue?teamId=nonsense&page=-3&view=other`,
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      expect(queueQuery(calls).get('teamId')).toBe(BILLING)
      expect(queueQuery(calls).get('page')).toBe('0')
      expect(failedCalls(calls)).toHaveLength(0)
    })

    it('falls back to the own team for a well-formed id no team has', async () => {
      const { calls } = renderQueue('SUPPORT', {
        url: '/review-queue?teamId=00000000-0000-0000-0000-0000000c0099',
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      expect(queueQuery(calls).get('teamId')).toBe(BILLING)
    })
  })

  describe('views and paging', () => {
    it('names each view with its count and keeps the awaiting one out of the URL', async () => {
      const { router } = renderQueue('SUPPORT', {
        world: { entries: [reviewQueueEntry(), second()], failed: [failedTriage()] },
      })
      await screen.findByRole('link', { name: /RET-1042/ })

      const awaiting = await screen.findByRole('button', { name: 'Awaiting review, 2 proposals' })
      expect(awaiting.getAttribute('aria-pressed')).toBe('true')
      expect(
        screen
          .getByRole('button', { name: 'Failed, 1 failed triage' })
          .getAttribute('aria-pressed'),
      ).toBe('false')
      expect(router.state.location.search).toBe('')
      expect(screen.getByRole('region', { name: 'Awaiting review' })).toBeTruthy()
    })

    it('switches to the failed triages in the URL, back to the first page, and asks for them alone', async () => {
      const { calls, router } = renderQueue('SUPPORT', {
        url: '/review-queue?page=1',
        world: { entries: [reviewQueueEntry()], failed: [failedTriage()] },
        overrides: [
          [
            '/api/triage/review-queue',
            () => jsonResponse({ items: [reviewQueueEntry()], total: 11 }),
          ],
        ],
      })
      await screen.findByRole('link', { name: /RET-1042/ })

      await userEvent.click(screen.getByRole('button', { name: /^Failed/ }))

      await screen.findByRole('link', { name: 'RET-1050 Cannot sign in with Okta' })
      expect(router.state.location.search).toBe('?view=failed')
      expect(failedCalls(calls).at(-1)?.url).toBe('/api/triage/failed?page=0&size=10')
      expect(screen.queryByLabelText('Proposed team')).toBeNull()
    })

    it('keeps the team across a trip to the failed triages and back', async () => {
      const { router } = renderQueue('SUPPORT', { url: '/review-queue?teamId=all' })
      await screen.findByRole('link', { name: /RET-1042/ })

      await userEvent.click(screen.getByRole('button', { name: /^Failed/ }))
      await waitFor(() => expect(router.state.location.search).toBe('?view=failed&teamId=all'))
      await userEvent.click(screen.getByRole('button', { name: /^Awaiting review/ }))
      await waitFor(() => expect(router.state.location.search).toBe('?teamId=all'))
    })

    it('writes nothing when the pressed view is pressed again', async () => {
      const { router } = renderQueue('SUPPORT')
      await screen.findByRole('link', { name: /RET-1042/ })

      await userEvent.click(screen.getByRole('button', { name: /^Awaiting review/ }))

      expect(router.state.location.search).toBe('')
    })

    it('pages the queue in the URL and shows the range', async () => {
      const items = Array.from({ length: 10 }, (_, index) =>
        reviewQueueEntry({}, `RET-${2000 + index}`, `Ticket ${index}`),
      )
      const { calls, router } = renderQueue('SUPPORT', {
        overrides: [['/api/triage/review-queue', () => jsonResponse({ items, total: 23 })]],
      })
      await screen.findByText('1–10 of 23')

      await userEvent.click(screen.getByRole('button', { name: 'Next' }))

      await waitFor(() => expect(router.state.location.search).toBe('?page=1'))
      await screen.findByText('11–20 of 23')
      expect(queueQuery(calls).get('page')).toBe('1')
    })

    it('moves a page past the end to the last page', async () => {
      const { router } = renderQueue('SUPPORT', {
        url: '/review-queue?page=7',
        overrides: [
          [
            '/api/triage/review-queue',
            (url) =>
              jsonResponse({
                items: url.includes('page=2') ? [reviewQueueEntry()] : [],
                total: 21,
              }),
          ],
        ],
      })

      await screen.findByRole('link', { name: /RET-1042/ })
      expect(router.state.location.search).toBe('?page=2')
    })
  })

  describe('states', () => {
    it('says nothing awaits review for the team shown, and offers every team', async () => {
      const { calls, router } = renderQueue('SUPPORT', {
        world: { entries: [], failed: [] },
      })

      expect(await screen.findByText('Nothing awaits review')).toBeTruthy()
      expect(screen.getByText('No proposal for Billing awaits review.')).toBeTruthy()

      await userEvent.click(screen.getByRole('button', { name: 'Show all teams' }))

      await waitFor(() => expect(router.state.location.search).toBe('?teamId=all'))
      await waitFor(() => expect(queueQuery(calls).has('teamId')).toBe(false))
      expect(
        screen.getByText(
          'No triage proposal awaits review. A clear-cut proposal is applied without a person.',
        ),
      ).toBeTruthy()
      expect(screen.queryByRole('button', { name: 'Show all teams' })).toBeNull()
    })

    it('says no triage has failed', async () => {
      renderQueue('SUPPORT', {
        url: '/review-queue?view=failed',
        world: { entries: [], failed: [] },
      })

      expect(await screen.findByText('No triage has failed')).toBeTruthy()
    })

    it('replaces a queue that never loaded with a failure it can try again', async () => {
      let failing = true
      const { calls } = renderQueue('SUPPORT', {
        overrides: [
          [
            '/api/triage/review-queue',
            () =>
              failing
                ? jsonResponse({ title: 'down', status: 500 }, 500)
                : jsonResponse({ items: [reviewQueueEntry()], total: 1 }),
          ],
        ],
      })

      expect(await screen.findByRole('alert')).toBeTruthy()
      failing = false
      await userEvent.click(screen.getByRole('button', { name: 'Try again' }))

      await screen.findByRole('link', { name: /RET-1042/ })
      expect(queueCalls(calls)).toHaveLength(2)
      expect(screen.queryByRole('alert')).toBeNull()
    })

    it('keeps the loaded queue on screen when a refresh fails', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] })
      let failing = false
      const { calls } = renderQueue('SUPPORT', {
        overrides: [
          [
            '/api/triage/review-queue',
            () =>
              failing
                ? jsonResponse({ title: 'down', status: 500 }, 500)
                : jsonResponse({ items: [reviewQueueEntry()], total: 1 }),
          ],
        ],
      })
      await vi.waitFor(() => expect(screen.getByRole('link', { name: /RET-1042/ })).toBeTruthy())

      failing = true
      await act(() => vi.advanceTimersByTimeAsync(30_000))
      await vi.waitFor(() => expect(queueCalls(calls)).toHaveLength(2))

      expect(screen.getByRole('link', { name: /RET-1042/ })).toBeTruthy()
      expect(screen.queryByRole('alert')).toBeNull()
    })

    it('asks for the queue, the failed triages and the counts again every 30 seconds', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] })
      const { calls } = renderQueue('SUPPORT')
      await vi.waitFor(() => expect(screen.getByRole('link', { name: /RET-1042/ })).toBeTruthy())
      const countCalls = () => calls.filter((call) => call.url === '/api/triage/counts')
      expect(queueCalls(calls)).toHaveLength(1)
      expect(countCalls()).toHaveLength(1)

      await act(() => vi.advanceTimersByTimeAsync(30_000))

      await vi.waitFor(() => expect(queueCalls(calls)).toHaveLength(2))
      await vi.waitFor(() => expect(countCalls()).toHaveLength(2))
    })
  })

  describe('failed triages', () => {
    it('gives the ticket, when and why it failed, and retries it', async () => {
      const world: World = {
        entries: [],
        failed: [failedTriage(), failedTriage({}, 'RET-1051', 'Second')],
      }
      const { calls } = renderQueue('SUPPORT', {
        url: '/review-queue?view=failed',
        world,
        overrides: [
          [
            '/api/tickets/RET-1050/triage/retry',
            () => {
              world.failed = world.failed.slice(1)
              return jsonResponse(ticketTriage({ state: 'PENDING_ANALYSIS', proposal: null }))
            },
          ],
        ],
      })

      expect(
        (
          await screen.findByRole('link', { name: 'RET-1050 Cannot sign in with Okta' })
        ).getAttribute('href'),
      ).toBe('/tickets/RET-1050')
      const failed = document.querySelector<HTMLElement>('li[data-reference="RET-1050"]')!
      const reason = within(failed).getByText(
        'The model answered twice with a team that does not exist.',
      )
      expect(reason.getAttribute('lang')).toBe('en')
      expect(
        within(failed)
          .getByText(/^Failed /)
          .getAttribute('datetime'),
      ).toBe('2026-10-08T08:30:00Z')

      await userEvent.click(screen.getByRole('button', { name: 'Retry the triage of RET-1050' }))

      await waitFor(() => expect(screen.queryByRole('link', { name: /RET-1050/ })).toBeNull())
      expect(posts(calls).map((call) => [call.url, call.body])).toEqual([
        ['/api/tickets/RET-1050/triage/retry', undefined],
      ])
      expect(screen.getByText('The triage of RET-1050 is pending analysis again.')).toBeTruthy()
      // The focus stays in the list, on the entry beside the one that went.
      expect(document.activeElement?.getAttribute('data-reference')).toBe('RET-1051')
    })

    it('says a retry was refused because the triage had not failed, and reads the list again', async () => {
      const world: World = { entries: [], failed: [failedTriage()] }
      const { calls } = renderQueue('SUPPORT', {
        url: '/review-queue?view=failed',
        world,
        overrides: [
          [
            '/api/tickets/RET-1050/triage/retry',
            () => {
              world.failed = []
              return problem('triage/not-failed', 409)
            },
          ],
        ],
      })
      await userEvent.click(await screen.findByRole('button', { name: /^Retry/ }))

      expect((await screen.findByRole('alert')).textContent).toBe(
        'RET-1050: This triage has not failed, or it was retried already.',
      )
      await screen.findByText('No triage has failed')
      expect(failedCalls(calls).length).toBeGreaterThanOrEqual(2)
    })
  })

  describe('reviewing', () => {
    it('takes a proposal, and the entry then names the reader as its reviewer', async () => {
      const world: World = { entries: [reviewQueueEntry()], failed: [] }
      const { calls } = renderQueue('SUPPORT', {
        world,
        overrides: [
          [
            `${REVIEW_URL}/take`,
            () => {
              world.entries = [reviewQueueEntry({ reviewer: { id: SUPPORT_ID, name: 'Jane Doe' } })]
              return jsonResponse(ticketTriage({ reviewer: { id: SUPPORT_ID, name: 'Jane Doe' } }))
            },
          ],
        ],
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      await review('RET-1042')

      await userEvent.click(screen.getByRole('button', { name: 'Take' }))

      await screen.findByText('Reviewer: you')
      expect(posts(calls).map((call) => call.url)).toEqual([`${REVIEW_URL}/take`])
      // Nothing to take any more, and the decisions are where they were.
      expect(screen.queryByRole('button', { name: /^Take/ })).toBeNull()
      expect(screen.getByRole('button', { name: 'Approve' })).toBeTruthy()
      expect(document.activeElement).toBe(screen.getByRole('group', { name: 'Review of RET-1042' }))
    })

    it('offers to take over a proposal a colleague took, and does not block the decisions', async () => {
      renderQueue('SUPPORT', {
        world: {
          entries: [reviewQueueEntry({ reviewer: { id: COLLEAGUE_ID, name: 'Tom Lee' } })],
          failed: [],
        },
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      await review('RET-1042')

      expect(screen.getByRole('button', { name: 'Take over' })).toBeTruthy()
      expect((screen.getByRole('button', { name: 'Approve' }) as HTMLButtonElement).disabled).toBe(
        false,
      )
    })

    it('approves with the id of the proposal the reader looked at, and the entry goes', async () => {
      const world: World = { entries: [reviewQueueEntry(), second()], failed: [] }
      const { calls } = renderQueue('SUPPORT', {
        world,
        overrides: [
          [
            `${REVIEW_URL}/approve`,
            () => {
              world.entries = world.entries.slice(1)
              return completed('APPROVED')
            },
          ],
        ],
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      await review('RET-1042')

      await userEvent.click(screen.getByRole('button', { name: 'Approve' }))

      await waitFor(() => expect(screen.queryByRole('link', { name: /RET-1042/ })).toBeNull())
      expect(posts(calls).map((call) => [call.url, call.body])).toEqual([
        [`${REVIEW_URL}/approve`, { proposalId: '00000000-0000-0000-0000-0000000f0001' }],
      ])
      // Said once for a reader who cannot see the row go, and the focus passes to the next entry.
      expect(screen.getByText('RET-1042 approved.')).toBeTruthy()
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Review RET-1043' }))
      // The queue, the failed list and the counts were read again.
      expect(queueCalls(calls).length).toBeGreaterThanOrEqual(2)
      expect(
        calls.filter((call) => call.url === '/api/triage/counts').length,
      ).toBeGreaterThanOrEqual(2)
    })

    it('hands the focus to the list when the last proposal is decided', async () => {
      const world: World = { entries: [reviewQueueEntry()], failed: [] }
      renderQueue('SUPPORT', {
        world,
        overrides: [
          [
            `${REVIEW_URL}/approve`,
            () => {
              world.entries = []
              return completed('APPROVED')
            },
          ],
        ],
      })
      await screen.findByRole('link', { name: /RET-1042/ })
      await review('RET-1042')

      await userEvent.click(screen.getByRole('button', { name: 'Approve' }))

      await screen.findByText('Nothing awaits review')
      expect(document.activeElement).toBe(screen.getByRole('region', { name: 'Awaiting review' }))
    })

    it('disables the decisions while one is sent, so it cannot be sent twice', async () => {
      let answer: () => void = () => {}
      const held = new Promise<void>((resolve) => (answer = resolve))
      const world: World = { entries: [reviewQueueEntry()], failed: [] }
      const { calls } = renderQueue('SUPPORT', {
        world,
        overrides: [[`${REVIEW_URL}/approve`, () => completed('APPROVED')]],
      })
      const answered = globalThis.fetch
      vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) =>
        String(input).endsWith('/approve')
          ? held.then(() => answered(input, init))
          : answered(input, init),
      )
      await screen.findByRole('link', { name: /RET-1042/ })
      await review('RET-1042')

      await userEvent.click(screen.getByRole('button', { name: 'Approve' }))

      for (const name of ['Approve', 'Correct', 'Dismiss', 'Take']) {
        expect((screen.getByRole('button', { name }) as HTMLButtonElement).disabled).toBe(true)
      }
      answer()
      await waitFor(() => expect(posts(calls)).toHaveLength(1))
      // Decided: the controls stay disabled until the entry goes.
      expect((screen.getByRole('button', { name: 'Approve' }) as HTMLButtonElement).disabled).toBe(
        true,
      )
    })

    describe('correcting', () => {
      it('unfolds a form under the buttons with the proposed values, and applies the changed ones', async () => {
        const world: World = { entries: [reviewQueueEntry()], failed: [] }
        const { calls } = renderQueue('SUPPORT', {
          world,
          overrides: [
            [
              `${REVIEW_URL}/correct`,
              () => {
                world.entries = []
                return completed('CORRECTED')
              },
            ],
          ],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')

        const correct = screen.getByRole('button', { name: 'Correct' })
        await userEvent.click(correct)

        expect(correct.getAttribute('aria-expanded')).toBe('true')
        const category = screen.getByLabelText('Category') as HTMLSelectElement
        const priority = screen.getByLabelText('Priority') as HTMLSelectElement
        const team = screen.getByLabelText('Team') as HTMLSelectElement
        expect([category.value, priority.value, team.value]).toEqual([
          'QUESTION',
          'NORMAL',
          BILLING,
        ])
        expect(document.activeElement).toBe(category)

        await userEvent.selectOptions(category, 'Bug')
        await userEvent.selectOptions(priority, 'High')
        await userEvent.selectOptions(team, 'Projects')
        await userEvent.click(screen.getByRole('button', { name: 'Apply correction' }))

        await waitFor(() => expect(screen.queryByRole('link', { name: /RET-1042/ })).toBeNull())
        expect(posts(calls).map((call) => [call.url, call.body])).toEqual([
          [
            `${REVIEW_URL}/correct`,
            {
              proposalId: '00000000-0000-0000-0000-0000000f0001',
              category: 'BUG',
              priority: 'HIGH',
              teamId: PROJECTS,
            },
          ],
        ])
        expect(screen.getByText('RET-1042 corrected.')).toBeTruthy()
      })

      it('folds the form away on Cancel and returns the focus to Correct, sending nothing', async () => {
        const { calls } = renderQueue('SUPPORT')
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')
        const correct = screen.getByRole('button', { name: 'Correct' })
        await userEvent.click(correct)

        await userEvent.click(screen.getByRole('button', { name: 'Cancel' }))

        expect(screen.queryByLabelText('Category')).toBeNull()
        expect(correct.getAttribute('aria-expanded')).toBe('false')
        expect(document.activeElement).toBe(correct)
        expect(posts(calls)).toHaveLength(0)
      })

      it('shows the form of one decision at a time', async () => {
        renderQueue('SUPPORT')
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')

        await userEvent.click(screen.getByRole('button', { name: 'Correct' }))
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss' }))

        expect(screen.queryByLabelText('Category')).toBeNull()
        expect(screen.getByLabelText('Reason')).toBeTruthy()
      })

      it('tells a value the server does not know under its field and puts the focus there', async () => {
        renderQueue('SUPPORT', {
          overrides: [
            [
              `${REVIEW_URL}/correct`,
              () =>
                problem('validation', 422, [
                  { field: 'teamId', code: 'teamId.unknown', message: 'Unknown team' },
                ]),
            ],
          ],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')
        await userEvent.click(screen.getByRole('button', { name: 'Correct' }))

        await userEvent.click(screen.getByRole('button', { name: 'Apply correction' }))

        const team = screen.getByLabelText('Team')
        await waitFor(() => expect(team.getAttribute('aria-invalid')).toBe('true'))
        expect(screen.getByText('Choose one of the listed values.')).toBeTruthy()
        expect(document.activeElement).toBe(team)
        expect(screen.getByLabelText('Category').getAttribute('aria-invalid')).toBeNull()
      })
    })

    describe('dismissing', () => {
      it('requires a reason before it sends anything, then sends it with the proposal id', async () => {
        const world: World = { entries: [reviewQueueEntry()], failed: [] }
        const { calls } = renderQueue('SUPPORT', {
          world,
          overrides: [
            [
              `${REVIEW_URL}/dismiss`,
              () => {
                world.entries = []
                return completed('DISMISSED')
              },
            ],
          ],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss' }))
        const reason = screen.getByLabelText('Reason')
        expect(document.activeElement).toBe(reason)

        await userEvent.type(reason, '   ')
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss proposal' }))

        expect(screen.getByText('This field is required.')).toBeTruthy()
        expect(reason.getAttribute('aria-invalid')).toBe('true')
        expect(posts(calls)).toHaveLength(0)

        await userEvent.type(reason, 'The customer wrote about something else')
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss proposal' }))

        await waitFor(() => expect(screen.queryByRole('link', { name: /RET-1042/ })).toBeNull())
        expect(posts(calls).map((call) => [call.url, call.body])).toEqual([
          [
            `${REVIEW_URL}/dismiss`,
            {
              proposalId: '00000000-0000-0000-0000-0000000f0001',
              reason: '   The customer wrote about something else',
            },
          ],
        ])
        expect(screen.getByText('RET-1042 dismissed.')).toBeTruthy()
      })

      it('holds the reason to 500 characters and says what the server found wrong with it', async () => {
        renderQueue('SUPPORT', {
          overrides: [
            [
              `${REVIEW_URL}/dismiss`,
              () =>
                problem('validation', 422, [
                  { field: 'reason', code: 'field.too-long', message: 'Too long' },
                ]),
            ],
          ],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss' }))
        const reason = screen.getByLabelText('Reason')
        expect(reason.getAttribute('maxlength')).toBe('500')

        await userEvent.type(reason, 'Because')
        await userEvent.click(screen.getByRole('button', { name: 'Dismiss proposal' }))

        expect(await screen.findByText('This text is too long.')).toBeTruthy()
        expect(document.activeElement).toBe(reason)
      })
    })

    describe('a refusal', () => {
      it.each([
        [
          'triage/not-awaiting-review',
          'RET-1042: This proposal no longer awaits review: someone else decided it, or a newer analysis replaced it.',
        ],
        [
          'triage/overridden',
          "RET-1042: Nothing was applied. Someone changed the ticket's category, priority or team, or resolved or closed it, after the analysis, so the proposal is overridden.",
        ],
        [
          'triage/needs-analysis-again',
          "RET-1042: Nothing was applied. The ticket's title or description changed after the analysis, so it will be analyzed again.",
        ],
        ['ticket/not-found', 'RET-1042: This ticket could not be found.'],
      ])(
        'on %s is told in the domain’s words and the queue is read again',
        async (slug, message) => {
          const world: World = { entries: [reviewQueueEntry(), second()], failed: [] }
          const { calls } = renderQueue('SUPPORT', {
            world,
            overrides: [
              [
                `${REVIEW_URL}/approve`,
                () => {
                  world.entries = world.entries.slice(1)
                  return problem(slug, slug === 'ticket/not-found' ? 404 : 409)
                },
              ],
            ],
          })
          await screen.findByRole('link', { name: /RET-1042/ })
          await review('RET-1042')

          await userEvent.click(screen.getByRole('button', { name: 'Approve' }))

          // The entry goes with the refetch, so the sentence outlives its controls.
          expect((await screen.findByRole('alert')).textContent).toBe(message)
          await waitFor(() => expect(screen.queryByRole('link', { name: /RET-1042/ })).toBeNull())
          expect(screen.getByRole('link', { name: /RET-1043/ })).toBeTruthy()
          expect(queueCalls(calls).length).toBeGreaterThanOrEqual(2)
        },
      )

      it('on a server error says something went wrong and keeps the entry and its decisions', async () => {
        renderQueue('SUPPORT', {
          overrides: [[`${REVIEW_URL}/approve`, () => jsonResponse({ status: 500 }, 500)]],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')

        await userEvent.click(screen.getByRole('button', { name: 'Approve' }))

        expect((await screen.findByRole('alert')).textContent).toBe(
          'RET-1042: Something went wrong. Please try again.',
        )
        expect(
          (screen.getByRole('button', { name: 'Approve' }) as HTMLButtonElement).disabled,
        ).toBe(false)
      })

      it('goes when the reader starts the next action', async () => {
        renderQueue('SUPPORT', {
          overrides: [[`${REVIEW_URL}/approve`, () => problem('triage/overridden', 409)]],
        })
        await screen.findByRole('link', { name: /RET-1042/ })
        await review('RET-1042')
        await userEvent.click(screen.getByRole('button', { name: 'Approve' }))
        await screen.findByRole('alert')

        await userEvent.click(screen.getByRole('button', { name: 'Correct' }))
        await userEvent.click(screen.getByRole('button', { name: 'Apply correction' }))

        await waitFor(() => expect(screen.queryByText(/Nothing was applied/)).toBeNull())
      })
    })
  })

  describe('who may open it', () => {
    it('gives a customer the not-found page and sends no triage request', async () => {
      const { calls } = renderQueue('USER')

      expect(await screen.findByText('Page not found')).toBeTruthy()
      await new Promise((resolve) => setTimeout(resolve, 50))
      expect(screen.queryByRole('region', { name: 'Awaiting review' })).toBeNull()
      expect(calls.some((call) => call.url.includes('/triage'))).toBe(false)
      expect(calls.some((call) => call.url.includes('/api/teams'))).toBe(false)
    })
  })

  it('reads in Polish', async () => {
    await i18n.changeLanguage('pl')
    renderQueue('SUPPORT', {
      overrides: [
        ['/api/auth/session', () => jsonResponse({ ...session('SUPPORT'), language: 'pl' })],
      ],
      world: {
        entries: [reviewQueueEntry({ reviewer: { id: COLLEAGUE_ID, name: 'Tom Lee' } })],
        failed: [failedTriage()],
      },
    })

    expect(await screen.findByRole('heading', { name: 'Kolejka przeglądu' })).toBeTruthy()
    await screen.findByRole('link', { name: /RET-1042/ })
    expect(screen.getByLabelText('Proponowany zespół')).toBeTruthy()
    expect(entry('RET-1042').getByText('Teraz: Błąd')).toBeTruthy()
    expect(entry('RET-1042').getByText('Przegląda: Tom Lee')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Przejrzyj RET-1042' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Czeka na przegląd, 1 propozycja' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Nieudane, 1 nieudany triaż' })).toBeTruthy()
  })
})
