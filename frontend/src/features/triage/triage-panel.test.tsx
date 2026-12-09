import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from '../../i18n/index.ts'
import { jsonResponse, renderElement, stubFetch } from '../../test/harness.tsx'
import { CURRENT_VALUES, ticketTriage, triageProposal } from './triage-fixtures.ts'
import { TriagePanel } from './triage-panel.tsx'
import type { TicketTriage, TriageDecision } from './use-triage.ts'

const TRIAGE_URL = '/api/tickets/RET-1042/triage'

const session = (role: 'USER' | 'SUPPORT') => ({
  id: '00000000-0000-0000-0000-000000000001',
  email: 'sam@example.com',
  displayName: 'Sam Support',
  roles: [role],
  language: 'en',
})

/** The triage panel as `role` sees it; each request answers the next entry of `answers` (the last repeats). */
function renderPanel(role: 'USER' | 'SUPPORT', ...answers: Array<TicketTriage | (() => Response)>) {
  let read = 0
  const calls = stubFetch([
    ['/api/auth/session', () => jsonResponse(session(role))],
    [
      TRIAGE_URL,
      () => {
        const answer = answers[Math.min(read++, answers.length - 1)]
        return typeof answer === 'function' ? answer() : jsonResponse(answer)
      },
    ],
  ])
  renderElement(<TriagePanel reference="RET-1042" current={CURRENT_VALUES} />)
  return { triageCalls: () => calls.filter((call) => call.url === TRIAGE_URL) }
}

const panel = () => screen.findByRole('region', { name: 'Triage' })

/** The ledger row of a field: the term's parent, which carries whether the proposal would change it. */
const row = (field: string) => {
  const element = screen.getByText(field, { selector: 'dt' }).parentElement
  if (element === null) throw new Error(`No row for ${field}`)
  return element
}

/**
 * Fake timers for the polling interval only. A stubbed response is read by the event loop
 * rather than by a timer, so what a request changes is waited for with `vi.waitFor`.
 */
const useFakePolling = () =>
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] })
const poll = () => act(() => vi.advanceTimersByTimeAsync(2000))
const loaded = (text: string) =>
  vi.waitFor(() => expect(within(screen.getByRole('region')).getByText(text)).toBeTruthy())

describe('TriagePanel', () => {
  afterEach(async () => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    await i18n.changeLanguage('en')
  })

  it('sets the proposed category, priority and team beside the ticket and marks those that would change', async () => {
    renderPanel('SUPPORT', ticketTriage())
    const region = within(await panel())

    expect(region.getByRole('status').dataset.state).toBe('AWAITING_REVIEW')
    expect(region.getByText('Awaiting review')).toBeTruthy()

    // Category and team differ from the ticket's; the priority does not.
    expect(row('Category').dataset.differs).toBe('true')
    expect(within(row('Category')).getByText('Question')).toBeTruthy()
    expect(within(row('Category')).getByText('Now: Bug')).toBeTruthy()
    expect(row('Priority').dataset.differs).toBe('false')
    expect(within(row('Priority')).getByText('Normal')).toBeTruthy()
    expect(within(row('Priority')).getByText('No change')).toBeTruthy()
    expect(row('Team').dataset.differs).toBe('true')
    expect(within(row('Team')).getByText('Billing')).toBeTruthy()
    expect(within(row('Team')).getByText('Now: Projects')).toBeTruthy()
  })

  it('says a field the ticket does not have yet is not set', async () => {
    renderElementWith({ category: null, team: null })
    await panel()

    expect(within(row('Category')).getByText('Now: not set')).toBeTruthy()
    expect(within(row('Team')).getByText('Now: not set')).toBeTruthy()
  })

  it('names each review reason with what it asks of the reviewer', async () => {
    renderPanel('SUPPORT', ticketTriage())
    const region = within(await panel())

    const reasons = region
      .getAllByRole('listitem')
      .filter((item) => item.dataset.reviewReason !== undefined)
    expect(reasons.map((item) => item.dataset.reviewReason)).toEqual([
      'AMBIGUOUS_CATEGORY',
      'NO_CLOSE_MATCH',
    ])
    expect(within(reasons[0]).getByText('Ambiguous category')).toBeTruthy()
    expect(within(reasons[0]).getByText('The ticket fits more than one category.')).toBeTruthy()
    expect(within(reasons[1]).getByText('No close match')).toBeTruthy()
  })

  it('calls a proposal with no review reason clear-cut', async () => {
    renderPanel('SUPPORT', ticketTriage({ proposal: triageProposal({ reviewReasons: [] }) }))
    const region = within(await panel())

    expect(
      region.getByText('This proposal is clear-cut: no review reason holds it for a person.'),
    ).toBeTruthy()
    expect(region.queryByText('Ambiguous category')).toBeNull()
  })

  it('shows the rationale in English and links its sources to their pages', async () => {
    renderPanel('SUPPORT', ticketTriage())
    const region = within(await panel())

    const rationale = region.getByText(/asks how to change the plan/)
    expect(rationale.getAttribute('lang')).toBe('en')
    expect(
      region.getByRole('link', { name: 'Billing, plans and invoices' }).getAttribute('href'),
    ).toBe('/knowledge/billing-and-plans')
    expect(
      region
        .getByRole('link', { name: 'RET-1024 Opening the CSV export in Excel' })
        .getAttribute('href'),
    ).toBe('/tickets/RET-1024')
  })

  it('shows the model call quietly in a footer, leaving the cost out when it was not reported', async () => {
    renderPanel('SUPPORT', ticketTriage())
    const region = within(await panel())

    expect(region.getByText('Prompt 3f9c2a71b0de')).toBeTruthy()
    expect(region.getByText('Model triage')).toBeTruthy()
    expect(region.getByText('Tokens 1,204 in, 310 out')).toBeTruthy()
    expect(region.getByText('Cost $0.0042')).toBeTruthy()
  })

  it('names the provider model that answered', async () => {
    renderPanel('SUPPORT', ticketTriage())

    expect(
      within(await panel()).getByText('Provider model gemini/gemini-3.5-flash-lite'),
    ).toBeTruthy()
  })

  it('says that a proposal stored before the provider model was recorded has none', async () => {
    renderPanel('SUPPORT', ticketTriage({ proposal: triageProposal({ providerModel: null }) }))
    const region = within(await panel())
    expect(region.getByText('Provider model not recorded')).toBeTruthy()
    expect(region.queryByText(/^Provider model gemini/)).toBeNull()
  })

  it('leaves the cost out when the analysis reported none', async () => {
    renderPanel('SUPPORT', ticketTriage({ proposal: triageProposal({ costUsd: null }) }))
    const region = within(await panel())

    expect(region.getByText('Tokens 1,204 in, 310 out')).toBeTruthy()
    expect(region.queryByText(/^Cost /)).toBeNull()
  })

  it('labels every triage state', async () => {
    const labels = {
      PENDING_ANALYSIS: 'Pending analysis',
      ANALYZING: 'Analyzing',
      AWAITING_REVIEW: 'Awaiting review',
      COMPLETED: 'Completed',
      FAILED: 'Failed',
    } as const
    for (const [state, text] of Object.entries(labels)) {
      renderPanel('SUPPORT', ticketTriage({ state: state as keyof typeof labels, proposal: null }))
      const status = within(await panel()).getByRole('status')
      expect(status.dataset.state).toBe(state)
      expect(within(status).getByText(text)).toBeTruthy()
      vi.unstubAllGlobals()
      document.body.replaceChildren()
    }
  })

  it('shows a state newer than this bundle by its code', async () => {
    renderPanel('SUPPORT', {
      ...ticketTriage({ proposal: null }),
      state: 'ESCALATED' as never,
    })

    expect(within(await panel()).getByText('ESCALATED')).toBeTruthy()
  })

  it('says a pending or running analysis is under way and asks for it again until it is done', async () => {
    useFakePolling()
    const { triageCalls } = renderPanel(
      'SUPPORT',
      ticketTriage({ state: 'PENDING_ANALYSIS', proposal: null }),
      ticketTriage({ state: 'ANALYZING', proposal: null }),
      ticketTriage(),
    )
    await loaded('Pending analysis')
    const region = within(screen.getByRole('region', { name: 'Triage' }))

    expect(region.getByText('Pending analysis')).toBeTruthy()
    expect(region.getByText('The analysis is under way. This updates by itself.')).toBeTruthy()
    expect(triageCalls()).toHaveLength(1)

    await poll()
    await loaded('Analyzing')
    expect(triageCalls()).toHaveLength(2)
    expect(region.getByText('The analysis is under way. This updates by itself.')).toBeTruthy()

    await poll()
    await loaded('Awaiting review')
    expect(triageCalls()).toHaveLength(3)
    expect(region.queryByText('The analysis is under way. This updates by itself.')).toBeNull()
    expect(row('Category').dataset.differs).toBe('true')

    // Done: nothing is asked for again.
    await act(() => vi.advanceTimersByTimeAsync(10_000))
    expect(triageCalls()).toHaveLength(3)
  })

  it('keeps the panel on screen when a refresh of a running analysis fails', async () => {
    useFakePolling()
    const { triageCalls } = renderPanel(
      'SUPPORT',
      ticketTriage({ state: 'ANALYZING', proposal: null }),
      () => jsonResponse({ title: 'down', status: 500 }, 500),
    )
    await loaded('Analyzing')
    const region = within(screen.getByRole('region', { name: 'Triage' }))

    await poll()
    await vi.waitFor(() => expect(triageCalls()).toHaveLength(2))
    expect(region.getByText('Analyzing')).toBeTruthy()
    expect(region.queryByRole('alert')).toBeNull()
  })

  it('tells why a failed triage failed, in the words the server gave', async () => {
    renderPanel(
      'SUPPORT',
      ticketTriage({
        state: 'FAILED',
        proposal: null,
        failureReason: 'The model answered twice with a team that does not exist.',
      }),
    )
    const region = within(await panel())

    expect(region.getByText('Failed')).toBeTruthy()
    const alert = region.getByRole('alert')
    expect(alert.textContent).toBe('The model answered twice with a team that does not exist.')
    expect(alert.getAttribute('lang')).toBe('en')
  })

  it('says a delayed analysis will be tried again, and why', async () => {
    renderPanel(
      'SUPPORT',
      ticketTriage({
        state: 'PENDING_ANALYSIS',
        proposal: null,
        failureReason: 'The model provider could not be reached.',
      }),
    )
    const region = within(await panel())

    expect(region.getByText('Pending analysis')).toBeTruthy()
    expect(region.getByText('The analysis will be tried again.')).toBeTruthy()
    expect(region.getByText('The model provider could not be reached.')).toBeTruthy()
    expect(region.queryByRole('alert')).toBeNull()
  })

  it('shows no panel for a ticket raised before triage existed', async () => {
    const { triageCalls } = renderPanel('SUPPORT', ticketTriage({ state: null, proposal: null }))

    await waitFor(() => expect(triageCalls()).toHaveLength(1))
    await act(() => Promise.resolve())
    expect(screen.queryByRole('region')).toBeNull()
    expect(screen.queryByText('Triage')).toBeNull()
  })

  it('never asks a customer for the triage and shows them no panel', async () => {
    const calls = stubFetch([['/api/auth/session', () => jsonResponse(session('USER'))]])
    renderElement(<TriagePanel reference="RET-1042" current={CURRENT_VALUES} />)

    await waitFor(() => expect(calls.some((call) => call.url === '/api/auth/session')).toBe(true))
    await act(() => Promise.resolve())

    expect(calls.some((call) => call.url.includes('/triage'))).toBe(false)
    expect(screen.queryByRole('region')).toBeNull()
  })

  it('replaces a triage that never loaded with a failure it can try again', async () => {
    const { triageCalls } = renderPanel(
      'SUPPORT',
      () => jsonResponse({ title: 'down', status: 500 }, 500),
      ticketTriage(),
    )
    const region = within(await panel())

    expect(await region.findByRole('alert')).toBeTruthy()
    await userEvent.click(region.getByRole('button', { name: 'Try again' }))

    expect(await region.findByText('Awaiting review')).toBeTruthy()
    expect(triageCalls()).toHaveLength(2)
    expect(region.queryByRole('alert')).toBeNull()
  })

  it('reads in Polish', async () => {
    await i18n.changeLanguage('pl')
    renderPanel('SUPPORT', ticketTriage())
    const region = within(await screen.findByRole('region', { name: 'Triaż' }))

    expect(region.getByText('Czeka na przegląd')).toBeTruthy()
    expect(within(row('Kategoria')).getByText('Pytanie')).toBeTruthy()
    expect(within(row('Kategoria')).getByText('Teraz: Błąd')).toBeTruthy()
    expect(within(row('Priorytet')).getByText('Bez zmian')).toBeTruthy()
    expect(region.getByText('Niejednoznaczna kategoria')).toBeTruthy()
    expect(region.getByText('Powody przeglądu')).toBeTruthy()
    expect(
      region.getByText(/^Tokeny: 1204 wej\., 310 wyj\.$|^Tokeny: 1 204 wej\., 310 wyj\.$/),
    ).toBeTruthy()
  })
})

const problem = (slug: string, status: number) =>
  jsonResponse({ type: `https://retrofit.app/problems/${slug}`, status }, status)

const ME = { id: '00000000-0000-0000-0000-000000000001', name: 'Sam Support' }
const TOM = { id: '00000000-0000-0000-0000-000000000002', name: 'Tom Lee' }

/**
 * The panel over a triage that the stubbed actions change: `actions` map an action's URL to what
 * it does to the triage, and answer with it unless they refuse.
 */
function renderDeciding(
  initial: TicketTriage,
  actions: Record<string, (current: TicketTriage) => TicketTriage | Response> = {},
) {
  let current = initial
  const calls = stubFetch([
    ['/api/auth/session', () => jsonResponse(session('SUPPORT'))],
    ...Object.entries(actions).map(([action, run]): [string, () => Response] => [
      `${TRIAGE_URL}/${action}`,
      () => {
        const answer = run(current)
        if (answer instanceof Response) return answer
        current = answer
        return jsonResponse(current)
      },
    ]),
    [TRIAGE_URL, () => jsonResponse(current)],
  ])
  renderElement(<TriagePanel reference="RET-1042" current={CURRENT_VALUES} />)
  return calls
}

const posts = (calls: ReturnType<typeof stubFetch>) =>
  calls.filter((call) => call.method === 'POST').map((call) => [call.url, call.body])

describe('TriagePanel review', () => {
  afterEach(async () => {
    vi.unstubAllGlobals()
    await i18n.changeLanguage('en')
  })

  it('says nobody has taken a proposal awaiting review and offers the decisions', async () => {
    renderDeciding(ticketTriage())
    const region = within(await panel())

    expect(region.getByText('Nobody has taken it yet')).toBeTruthy()
    const decisions = region.getByRole('group', { name: 'Review of RET-1042' })
    for (const name of ['Approve', 'Correct', 'Dismiss', 'Take']) {
      expect(within(decisions).getByRole('button', { name })).toBeTruthy()
    }
  })

  it('names the reviewer, and offers to take over from a colleague', async () => {
    renderDeciding(ticketTriage({ reviewer: TOM }))
    const region = within(await panel())

    expect(region.getByText('Reviewer: Tom Lee')).toBeTruthy()
    expect(region.getByRole('button', { name: 'Take over' })).toBeTruthy()
  })

  it('offers neither taking nor decisions on a proposal the reader holds, other than the decisions', async () => {
    renderDeciding(ticketTriage({ reviewer: ME }))
    const region = within(await panel())

    expect(region.getByText('Reviewer: you')).toBeTruthy()
    expect(region.queryByRole('button', { name: /^Take/ })).toBeNull()
    expect(region.getByRole('button', { name: 'Approve' })).toBeTruthy()
  })

  it('takes a proposal and then names the reader as its reviewer', async () => {
    const calls = renderDeciding(ticketTriage(), {
      take: (current) => ({ ...current, reviewer: ME }),
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Take' }))

    await region.findByText('Reviewer: you')
    expect(posts(calls)).toEqual([[`${TRIAGE_URL}/take`, undefined]])
  })

  it('approves with the proposal’s id, says how the triage ended and moves the focus to the state', async () => {
    const calls = renderDeciding(ticketTriage(), {
      approve: (current) => ({
        ...current,
        state: 'COMPLETED',
        outcome: 'APPROVED',
        proposal: triageProposal({
          decision: {
            decidedBy: ME,
            decidedAt: '2026-10-08T09:14:00Z',
            category: 'QUESTION',
            priority: 'NORMAL',
            team: { id: '00000000-0000-0000-0000-0000000c0001', name: 'Billing' },
            dismissalReason: null,
          },
        }),
      }),
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Approve' }))

    expect(await region.findByText('Approved')).toBeTruthy()
    expect(posts(calls)).toEqual([
      [`${TRIAGE_URL}/approve`, { proposalId: '00000000-0000-0000-0000-0000000f0001' }],
    ])
    expect(region.getByText(/^By Sam Support, /)).toBeTruthy()
    expect(region.queryByRole('group', { name: 'Review of RET-1042' })).toBeNull()
    expect(document.activeElement).toBe(region.getByRole('status'))
  })

  it('corrects with a form prefilled with the proposed values', async () => {
    const calls = renderDeciding(ticketTriage(), {
      correct: (current) => ({ ...current, state: 'COMPLETED', outcome: 'CORRECTED' }),
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Correct' }))
    expect((region.getByLabelText('Category') as HTMLSelectElement).value).toBe('QUESTION')
    await userEvent.selectOptions(region.getByLabelText('Priority'), 'Critical')
    await userEvent.click(region.getByRole('button', { name: 'Apply correction' }))

    expect(await region.findByText('Corrected')).toBeTruthy()
    expect(posts(calls)).toEqual([
      [
        `${TRIAGE_URL}/correct`,
        {
          proposalId: '00000000-0000-0000-0000-0000000f0001',
          category: 'QUESTION',
          priority: 'CRITICAL',
          teamId: '00000000-0000-0000-0000-0000000c0001',
        },
      ],
    ])
  })

  it('dismisses with a reason', async () => {
    const calls = renderDeciding(ticketTriage(), {
      dismiss: (current) => ({ ...current, state: 'COMPLETED', outcome: 'DISMISSED' }),
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Dismiss' }))
    await userEvent.type(region.getByLabelText('Reason'), 'Wrong ticket')
    await userEvent.click(region.getByRole('button', { name: 'Dismiss proposal' }))

    expect(await region.findByText('Dismissed')).toBeTruthy()
    expect(posts(calls)).toEqual([
      [
        `${TRIAGE_URL}/dismiss`,
        { proposalId: '00000000-0000-0000-0000-0000000f0001', reason: 'Wrong ticket' },
      ],
    ])
  })

  it('tells that a person changed the ticket, and shows the triage as overridden', async () => {
    renderDeciding(ticketTriage(), {
      approve: (current) => {
        current.state = 'COMPLETED'
        current.outcome = 'OVERRIDDEN'
        return problem('triage/overridden', 409)
      },
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Approve' }))

    expect((await region.findByRole('alert')).textContent).toBe(
      "RET-1042: Nothing was applied. Someone changed the ticket's category, priority or team, or resolved or closed it, after the analysis, so the proposal is overridden.",
    )
    expect(await region.findByText('Overridden')).toBeTruthy()
    expect(region.queryByRole('group', { name: 'Review of RET-1042' })).toBeNull()
  })

  it('tells that the title or description changed, and shows the triage pending analysis again', async () => {
    renderDeciding(ticketTriage(), {
      approve: (current) => {
        current.state = 'PENDING_ANALYSIS'
        current.proposal = null
        return problem('triage/needs-analysis-again', 409)
      },
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Approve' }))

    expect((await region.findByRole('alert')).textContent).toBe(
      "RET-1042: Nothing was applied. The ticket's title or description changed after the analysis, so it will be analyzed again.",
    )
    expect(await region.findByText('Pending analysis')).toBeTruthy()
  })

  it('tells that someone else decided, and shows how the triage ended', async () => {
    renderDeciding(ticketTriage(), {
      dismiss: (current) => {
        current.state = 'COMPLETED'
        current.outcome = 'APPROVED'
        return problem('triage/not-awaiting-review', 409)
      },
    })
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Dismiss' }))
    await userEvent.type(region.getByLabelText('Reason'), 'No')
    await userEvent.click(region.getByRole('button', { name: 'Dismiss proposal' }))

    expect((await region.findByRole('alert')).textContent).toMatch(
      /^RET-1042: This proposal no longer awaits review/,
    )
    expect(await region.findByText('Approved')).toBeTruthy()
  })

  it('retries a failed triage and then shows it pending analysis', async () => {
    const calls = renderDeciding(
      ticketTriage({ state: 'FAILED', proposal: null, failureReason: 'The model is down.' }),
      {
        retry: (current) => ({
          ...current,
          state: 'PENDING_ANALYSIS',
          failureReason: null,
        }),
      },
    )
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: 'Retry the triage of RET-1042' }))

    expect(await region.findByText('Pending analysis')).toBeTruthy()
    expect(posts(calls)).toEqual([[`${TRIAGE_URL}/retry`, undefined]])
    expect(region.queryByRole('button', { name: /^Retry/ })).toBeNull()
    expect(document.activeElement).toBe(region.getByRole('status'))
  })

  it('says a retry was refused because the triage had not failed', async () => {
    renderDeciding(
      ticketTriage({ state: 'FAILED', proposal: null, failureReason: 'The model is down.' }),
      { retry: () => problem('triage/not-failed', 409) },
    )
    const region = within(await panel())

    await userEvent.click(region.getByRole('button', { name: /^Retry/ }))

    await waitFor(() =>
      expect(
        region
          .getAllByRole('alert')
          .some((alert) => alert.textContent?.startsWith('RET-1042: This triage has not failed')),
      ).toBe(true),
    )
  })

  describe('a completed triage', () => {
    const decision: TriageDecision = {
      decidedBy: ME,
      decidedAt: '2026-10-08T09:14:00Z',
      category: 'QUESTION',
      priority: 'NORMAL',
      team: { id: '00000000-0000-0000-0000-0000000c0001', name: 'Billing' },
      dismissalReason: null,
    }

    async function completedPanel(
      outcome: NonNullable<TicketTriage['outcome']>,
      decided: Partial<TriageDecision> | null,
    ) {
      renderDeciding(
        ticketTriage({
          state: 'COMPLETED',
          outcome,
          proposal: triageProposal({ decision: decided && { ...decision, ...decided } }),
        }),
      )
      return within(await screen.findByRole('region'))
    }

    it('says a clear-cut proposal was applied without a person', async () => {
      const region = await completedPanel('APPLIED_AUTOMATICALLY', null)

      expect(region.getByText('Applied automatically')).toBeTruthy()
      expect(
        region.getByText('The proposal was clear-cut, so no person had to review it.'),
      ).toBeTruthy()
      expect(region.queryByText(/^By /)).toBeNull()
      expect(region.queryByRole('button')).toBeNull()
    })

    it('says who approved the proposal and when', async () => {
      const region = await completedPanel('APPROVED', {})

      expect(region.getByText('Approved')).toBeTruthy()
      expect(region.getByText(/^By Sam Support, /)).toBeTruthy()
      expect(region.queryByText(/proposed:/)).toBeNull()
    })

    it('says who corrected the proposal and names the applied values that differ from the proposed ones', async () => {
      const region = await completedPanel('CORRECTED', {
        category: 'BUG',
        priority: 'NORMAL',
        team: { id: '00000000-0000-0000-0000-0000000c0002', name: 'Projects' },
      })

      expect(region.getByText('Corrected')).toBeTruthy()
      expect(region.getByText(/^By Sam Support, /)).toBeTruthy()
      expect(region.getByText('Category: Bug (proposed: Question)')).toBeTruthy()
      expect(region.getByText('Team: Projects (proposed: Billing)')).toBeTruthy()
      // The priority is the proposed one.
      expect(region.queryByText(/^Priority: /)).toBeNull()
    })

    it('says who dismissed the proposal and why', async () => {
      const region = await completedPanel('DISMISSED', {
        category: null,
        priority: null,
        team: null,
        dismissalReason: 'Wrong ticket',
      })

      expect(region.getByText('Dismissed')).toBeTruthy()
      expect(region.getByText('The ticket was left as it was.')).toBeTruthy()
      expect(region.getByText(/^By Sam Support, /)).toBeTruthy()
      expect(region.getByText('Reason: “Wrong ticket”')).toBeTruthy()
    })

    it('says a person changed the ticket after the analysis', async () => {
      const region = await completedPanel('OVERRIDDEN', null)

      expect(region.getByText('Overridden')).toBeTruthy()
      expect(region.getByText(/so the proposal was discarded and nothing was applied/)).toBeTruthy()
    })

    it('says a proposal is kept in shadow and shows no values, rationale or sources', async () => {
      renderDeciding(
        ticketTriage({
          state: 'COMPLETED',
          outcome: 'SHADOW',
          proposal: null,
          shadowProposal: true,
        }),
      )
      const region = within(await screen.findByRole('region'))

      expect(region.getByText('Kept in shadow')).toBeTruthy()
      expect(region.getByText(/^A proposal is kept in shadow: it was not applied/)).toBeTruthy()
      expect(screen.queryByText('Category', { selector: 'dt' })).toBeNull()
      expect(screen.queryByText('Billing')).toBeNull()
      expect(screen.queryByText(/billing article answers/)).toBeNull()
      expect(region.queryByRole('button')).toBeNull()
    })

    it('shows a compared shadow proposal beside what the person decided and marks the differing field in words', async () => {
      renderDeciding(
        ticketTriage({
          state: 'COMPLETED',
          outcome: 'SHADOW',
          shadowProposal: true,
          proposal: triageProposal({ mode: 'SHADOW', reviewReasons: [] }),
          personsValues: { category: 'QUESTION', priority: 'HIGH', team: 'Billing' },
        }),
      )
      const region = within(await panel())

      expect(region.getByText(/shown beside what a person decided/)).toBeTruthy()
      expect(within(row('Category')).getByText('Question')).toBeTruthy()
      expect(within(row('Category')).getByText('Same as decided')).toBeTruthy()
      expect(row('Category').dataset.differs).toBe('false')
      expect(within(row('Priority')).getByText('Normal')).toBeTruthy()
      expect(within(row('Priority')).getByText('Decided: High')).toBeTruthy()
      expect(row('Priority').dataset.differs).toBe('true')
      expect(within(row('Team')).getByText('Billing')).toBeTruthy()
      expect(within(row('Team')).getByText('Same as decided')).toBeTruthy()
      expect(region.getByText(/billing article answers/)).toBeTruthy()
      expect(region.queryByText(/^Now:/)).toBeNull()
    })

    it('sets a proposal against a category the person left empty and says the team differs', async () => {
      renderDeciding(
        ticketTriage({
          state: 'COMPLETED',
          outcome: 'SHADOW',
          shadowProposal: true,
          proposal: triageProposal({ mode: 'SHADOW', reviewReasons: [] }),
          personsValues: { category: null, priority: 'NORMAL', team: 'Projects' },
        }),
      )
      await panel()

      expect(within(row('Category')).getByText('Decided: not set')).toBeTruthy()
      expect(row('Category').dataset.differs).toBe('true')
      expect(within(row('Team')).getByText('Decided: Projects')).toBeTruthy()
      expect(row('Team').dataset.differs).toBe('true')
      expect(row('Priority').dataset.differs).toBe('false')
    })

    it('shows an outcome newer than this bundle by its code', async () => {
      const region = await completedPanel('EXPIRED' as never, null)

      expect(region.getByText('EXPIRED')).toBeTruthy()
    })

    it('reads in Polish', async () => {
      await i18n.changeLanguage('pl')
      const region = await completedPanel('DISMISSED', {
        category: null,
        priority: null,
        team: null,
        dismissalReason: 'Błędne zgłoszenie',
      })

      expect(region.getByText('Odrzucona')).toBeTruthy()
      expect(region.getByText('Zgłoszenie pozostało bez zmian.')).toBeTruthy()
      expect(region.getByText(/^Decyzja: Sam Support, /)).toBeTruthy()
      expect(region.getByText('Powód: „Błędne zgłoszenie”')).toBeTruthy()
    })
  })
})

/** The panel for a ticket holding `current` instead of the usual fixture values. */
function renderElementWith(current: Partial<typeof CURRENT_VALUES>) {
  stubFetch([
    ['/api/auth/session', () => jsonResponse(session('SUPPORT'))],
    [TRIAGE_URL, () => jsonResponse(ticketTriage())],
  ])
  renderElement(<TriagePanel reference="RET-1042" current={{ ...CURRENT_VALUES, ...current }} />)
}
