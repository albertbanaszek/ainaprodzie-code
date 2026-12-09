import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import i18n from '../../i18n/index.ts'
import { jsonResponse, renderRoutes, stubFetch, type FetchCall } from '../../test/harness.tsx'
import { SessionGate } from '../auth/session-gate.tsx'
import { TriageModesRoute } from './triage-modes-page.tsx'
import { promptVersionNumbers } from './triage-fixtures.ts'
import type { OrganizationTriageMode, TriageMode, TriageModeChange } from './use-triage-modes.ts'
import type { TriageNumbers } from './use-triage-numbers.ts'

const SUPPORT_ID = '00000000-0000-0000-0000-00000000a001'
const ACME = '00000000-0000-0000-0000-0000000b0001'
const GLOBEX = '00000000-0000-0000-0000-0000000b0002'
const INITECH = '00000000-0000-0000-0000-0000000b0003'

const session = (role: 'USER' | 'SUPPORT', language = 'en') => ({
  id: SUPPORT_ID,
  email: 'jane@example.com',
  displayName: 'Jane Doe',
  roles: [role],
  language,
})

const problem = (slug: string, status: number) =>
  jsonResponse({ type: `https://retrofit.app/problems/${slug}`, status }, status)

/** What the server holds: the ceiling, the organizations with their modes and the history, which the stubbed changes update. */
interface World {
  ceiling: TriageMode
  modes: OrganizationTriageMode[]
  changes: TriageModeChange[]
  numbers: TriageNumbers
}

const LADDER: TriageMode[] = ['STOPPED', 'SHADOW', 'REVIEW', 'AUTOMATIC']

/** The lower of the mode and the ceiling, as the server answers it. */
const applying = (mode: TriageMode, ceiling: TriageMode) =>
  LADDER[Math.min(LADDER.indexOf(mode), LADDER.indexOf(ceiling))]

const organization = (id: string, name: string) => ({ id, name })

const seeded = (): World => ({
  ceiling: 'AUTOMATIC',
  modes: [
    { organization: organization(ACME, 'Acme Corp'), mode: 'AUTOMATIC', applying: 'AUTOMATIC' },
    { organization: organization(GLOBEX, 'Globex'), mode: 'REVIEW', applying: 'REVIEW' },
    { organization: organization(INITECH, 'Initech'), mode: 'SHADOW', applying: 'SHADOW' },
  ],
  changes: [
    {
      organization: organization(GLOBEX, 'Globex'),
      changedBy: { id: SUPPORT_ID, name: 'Ivy Ingram' },
      changedAt: '2026-12-08T09:30:00Z',
      before: 'AUTOMATIC',
      after: 'REVIEW',
    },
  ],
  numbers: {
    items: [
      {
        organization: organization(ACME, 'Acme Corp'),
        versions: [
          promptVersionNumbers({
            promptVersion: 'a8acc4b51c0f',
            review: {
              approved: 0,
              corrected: 0,
              dismissed: 0,
              correctionShare: null,
              decidedWithoutReviewReason: 0,
              approvedWithoutReviewReason: 0,
            },
            automatic: { applied: 9, overridden: 2 },
          }),
        ],
      },
      {
        organization: organization(GLOBEX, 'Globex'),
        versions: [
          promptVersionNumbers({
            promptVersion: '3f9c2a71b0de',
            review: {
              approved: 3,
              corrected: 1,
              dismissed: 1,
              correctionShare: 0.25,
              decidedWithoutReviewReason: 3,
              approvedWithoutReviewReason: 2,
            },
          }),
          promptVersionNumbers({
            promptVersion: 'a8acc4b51c0f',
            review: {
              approved: 0,
              corrected: 2,
              dismissed: 0,
              correctionShare: 1,
              decidedWithoutReviewReason: 0,
              approvedWithoutReviewReason: 0,
            },
          }),
        ],
      },
      { organization: organization(INITECH, 'Initech'), versions: [] },
    ],
  },
})

function renderModes(
  role: 'USER' | 'SUPPORT',
  world: World = seeded(),
  options: {
    change?: (organizationId: string, body: unknown) => Response
    ceiling?: () => Response
    numbers?: () => Response
    language?: string
    url?: string
  } = {},
) {
  const calls = stubFetch([
    ['/api/auth/session', () => jsonResponse(session(role, options.language))],
    [
      '/api/triage/modes/',
      (url) => {
        const call = calls.findLast((each) => each.url === url && each.method === 'PUT')
        const organizationId = url.split('/').at(-1) ?? ''
        if (options.change !== undefined) return options.change(organizationId, call?.body)
        const entry = world.modes.find((each) => each.organization.id === organizationId)
        if (entry === undefined) return problem('organization/not-found', 404)
        const mode = (call?.body as { mode: TriageMode } | undefined)?.mode
        if (mode === undefined) return problem('validation', 422)
        world.changes.unshift({
          organization: entry.organization,
          changedBy: { id: SUPPORT_ID, name: 'Jane Doe' },
          changedAt: '2026-12-09T07:00:00Z',
          before: entry.mode,
          after: mode,
        })
        entry.mode = mode
        entry.applying = applying(mode, world.ceiling)
        return jsonResponse(entry)
      },
    ],
    [
      '/api/triage/ceiling',
      () => {
        if (options.ceiling !== undefined) return options.ceiling()
        const call = calls.findLast((each) => each.url === '/api/triage/ceiling')
        const mode = (call?.body as { mode: TriageMode } | undefined)?.mode
        if (mode === undefined) return problem('validation', 422)
        world.changes.unshift({
          organization: null,
          changedBy: { id: SUPPORT_ID, name: 'Jane Doe' },
          changedAt: '2026-12-09T07:05:00Z',
          before: world.ceiling,
          after: mode,
        })
        world.ceiling = mode
        for (const entry of world.modes) entry.applying = applying(entry.mode, world.ceiling)
        return jsonResponse({ mode })
      },
    ],
    [
      '/api/triage/mode-changes',
      (url) => {
        const query = new URL(url, 'http://localhost').searchParams
        const size = Number(query.get('size'))
        const from = Number(query.get('page')) * size
        return jsonResponse({
          items: world.changes.slice(from, from + size),
          total: world.changes.length,
        })
      },
    ],
    ['/api/triage/numbers', () => options.numbers?.() ?? jsonResponse(world.numbers)],
    ['/api/triage/modes', () => jsonResponse({ ceiling: world.ceiling, items: world.modes })],
  ])
  const router = renderRoutes(
    [
      {
        path: '/triage-modes',
        element: (
          <SessionGate>
            <TriageModesRoute />
          </SessionGate>
        ),
      },
    ],
    options.url ?? '/triage-modes',
  )
  return { calls, world, router }
}

const puts = (calls: FetchCall[]) => calls.filter((call) => call.method === 'PUT')

/** The button that opens the menu of one organization's mode, named after its current mode. */
const modeButton = (organization: string, mode: string) =>
  screen.findByRole('button', { name: `Triage mode of ${organization}, ${mode}` })

const ceilingButton = (mode: string) =>
  screen.findByRole('button', { name: `Triage ceiling, ${mode}` })

const choose = async (button: Promise<HTMLElement>, option: string) => {
  await userEvent.click(await button)
  await menuFocused()
  await userEvent.click(await screen.findByRole('menuitemradio', { name: option }))
}

/** The open menu takes the focus a frame after it opens, and a choice made before that is lost on a slow machine. */
const menuFocused = () =>
  waitFor(() => {
    const menu = screen.getByRole('menu')
    expect(menu.contains(document.activeElement)).toBe(true)
  })

/** The row of an organization: the row of its mode's control, whatever the layout. */
const rowOf = async (organization: string) => {
  const control = await screen.findByRole('button', {
    name: new RegExp(`^Triage mode of ${organization},`),
  })
  const row = control.closest('[role="row"]')
  if (row === null) throw new Error(`No row for ${organization}`)
  return within(row as HTMLElement)
}

describe('TriageModesPage', () => {
  afterEach(async () => {
    vi.unstubAllGlobals()
    await i18n.changeLanguage('en')
  })

  it('shows the ceiling and the three organizations, each with its mode and the mode that applies', async () => {
    renderModes('SUPPORT')

    expect(await ceilingButton('Automatic')).toBeTruthy()
    expect(await modeButton('Acme Corp', 'Automatic')).toBeTruthy()
    expect(await modeButton('Globex', 'Review')).toBeTruthy()
    expect(await modeButton('Initech', 'Shadow')).toBeTruthy()
    expect(screen.getByText('Applies: Automatic')).toBeTruthy()
    expect(screen.getByText('Applies: Review')).toBeTruthy()
    expect(screen.getByText('Applies: Shadow')).toBeTruthy()
    expect(screen.getByRole('heading', { level: 1, name: 'Triage modes' })).toBeTruthy()
    expect(screen.getAllByRole('row').map((row) => row.textContent)).toHaveLength(4)
  })

  it('lists the modes of the ladder in the menu of a row, the current one checked', async () => {
    renderModes('SUPPORT')

    await userEvent.click(await modeButton('Globex', 'Review'))

    const items = await screen.findAllByRole('menuitemradio')
    expect(items.map((item) => [item.textContent, item.getAttribute('aria-checked')])).toEqual([
      ['Stopped', 'false'],
      ['Shadow', 'false'],
      ['Review', 'true'],
      ['Automatic', 'false'],
    ])
    // A menu left open would leak into the next test.
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('menuitemradio')).toBeNull())
  })

  it('announces a change of mode and keeps it after a reload', async () => {
    const { calls, world } = renderModes('SUPPORT')

    await choose(modeButton('Acme Corp', 'Automatic'), 'Review')

    expect(await screen.findByText('Acme Corp: triage mode set to Review.')).toBeTruthy()
    expect(puts(calls).map((call) => [call.url, call.body])).toEqual([
      [`/api/triage/modes/${ACME}`, { mode: 'REVIEW' }],
    ])
    expect(await modeButton('Acme Corp', 'Review')).toBeTruthy()
    // The history lists the change once it is read again.
    expect(await screen.findByText('Acme Corp: Automatic to Review')).toBeTruthy()

    cleanup()
    renderModes('SUPPORT', world)

    expect(await modeButton('Acme Corp', 'Review')).toBeTruthy()
  })

  it('stops one organization on its own', async () => {
    const { calls } = renderModes('SUPPORT')

    await choose(modeButton('Globex', 'Review'), 'Stopped')

    expect(await screen.findByText('Globex: triage mode set to Stopped.')).toBeTruthy()
    expect(puts(calls).map((call) => call.body)).toEqual([{ mode: 'STOPPED' }])
  })

  it('offers shadow for an organization and for the ceiling', async () => {
    const { calls } = renderModes('SUPPORT')

    await choose(modeButton('Globex', 'Review'), 'Shadow')

    expect(await screen.findByText('Globex: triage mode set to Shadow.')).toBeTruthy()
    expect(await modeButton('Globex', 'Shadow')).toBeTruthy()

    await choose(ceilingButton('Automatic'), 'Shadow')

    expect(await screen.findByText('Triage ceiling set to Shadow.')).toBeTruthy()
    expect(puts(calls).map((call) => [call.url, call.body])).toEqual([
      [`/api/triage/modes/${GLOBEX}`, { mode: 'SHADOW' }],
      ['/api/triage/ceiling', { mode: 'SHADOW' }],
    ])
    await waitFor(() =>
      expect(screen.getAllByText('Applies: Shadow, capped by the ceiling')).toHaveLength(1),
    )
  })

  it('keeps the control enabled and focused while a mode saves, and ignores a choice made meanwhile', async () => {
    const { calls } = renderModes('SUPPORT')
    // A write waits for `release` before the server stub sees it, so `sent` is what left the page.
    const answer = fetch
    const sent: string[] = []
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if (init?.method === 'PUT') {
          sent.push(String(input))
          await gate
        }
        return answer(input, init)
      }),
    )

    await choose(modeButton('Globex', 'Review'), 'Stopped')

    const button = await modeButton('Globex', 'Review')
    expect(await screen.findByText('Saving…')).toBeTruthy()
    expect(button.getAttribute('aria-busy')).toBe('true')
    expect((button as HTMLButtonElement).disabled).toBe(false)
    await waitFor(() => expect(document.activeElement).toBe(button))
    // A choice in another control, while the save runs, sends nothing.
    await choose(ceilingButton('Automatic'), 'Stopped')
    expect(sent).toEqual([`/api/triage/modes/${GLOBEX}`])

    release()

    expect(await screen.findByText('Globex: triage mode set to Stopped.')).toBeTruthy()
    expect(puts(calls)).toHaveLength(1)
  })

  it('keeps the history page in the URL, so a reload shows the same page', async () => {
    const world = seeded()
    world.changes = Array.from({ length: 12 }, (_, index) => ({
      organization: organization(GLOBEX, 'Globex'),
      changedBy: { id: SUPPORT_ID, name: 'Ivy Ingram' },
      changedAt: `2026-12-08T09:${String(30 - index).padStart(2, '0')}:00Z`,
      before: index % 2 === 0 ? 'AUTOMATIC' : 'REVIEW',
      after: index % 2 === 0 ? 'REVIEW' : 'AUTOMATIC',
    }))
    const { calls, router } = renderModes('SUPPORT', world)
    const history = within(await screen.findByRole('region', { name: 'History' }))
    await history.findByText('1–10 of 12')

    await userEvent.click(history.getByRole('button', { name: 'Next' }))

    await history.findByText('11–12 of 12')
    expect(router.state.location.search).toBe('?page=1')

    cleanup()
    const reloaded = renderModes('SUPPORT', world, { url: '/triage-modes?page=1' })

    await within(await screen.findByRole('region', { name: 'History' })).findByText('11–12 of 12')
    expect(reloaded.router.state.location.search).toBe('?page=1')
    expect(
      calls.filter((call) => call.url.includes('mode-changes')).map((call) => call.url),
    ).toContain('/api/triage/mode-changes?page=1&size=10')

    await userEvent.click(
      within(screen.getByRole('region', { name: 'History' })).getByRole('button', {
        name: 'Previous',
      }),
    )

    await waitFor(() => expect(reloaded.router.state.location.search).toBe(''))
  })

  it('moves a history page past the end to the last page', async () => {
    const world = seeded()
    world.changes = Array.from({ length: 12 }, (_, index) => ({
      organization: organization(GLOBEX, 'Globex'),
      changedBy: { id: SUPPORT_ID, name: 'Ivy Ingram' },
      changedAt: `2026-12-08T09:${String(30 - index).padStart(2, '0')}:00Z`,
      before: 'AUTOMATIC' as const,
      after: 'REVIEW' as const,
    }))
    const { router } = renderModes('SUPPORT', world, { url: '/triage-modes?page=9' })

    await within(await screen.findByRole('region', { name: 'History' })).findByText('11–12 of 12')
    expect(router.state.location.search).toBe('?page=1')
  })

  it('never changes a mode on the way past another with the arrow keys', async () => {
    const { calls } = renderModes('SUPPORT')

    const button = await modeButton('Globex', 'Review')
    button.focus()
    await userEvent.keyboard('{Enter}')
    const highlighted = () =>
      screen
        .getAllByRole('menuitemradio')
        .filter((item) => item.hasAttribute('data-highlighted'))
        .map((item) => item.textContent)
    // Opened with the keyboard, the menu highlights an item once it has the focus.
    await waitFor(() => expect(highlighted()).toHaveLength(1))
    await userEvent.keyboard('{ArrowUp}{ArrowDown}{End}')
    await waitFor(() => expect(highlighted()).toEqual(['Automatic']))

    expect(puts(calls)).toHaveLength(0)

    await userEvent.keyboard('{Enter}')

    expect(await screen.findByText('Globex: triage mode set to Automatic.')).toBeTruthy()
    expect(puts(calls).map((call) => call.body)).toEqual([{ mode: 'AUTOMATIC' }])
  })

  it('lowers the mode that applies in every row when the ceiling is set, and says it', async () => {
    const { calls } = renderModes('SUPPORT')

    await choose(ceilingButton('Automatic'), 'Stopped')

    expect(await screen.findByText('Triage ceiling set to Stopped.')).toBeTruthy()
    expect(puts(calls).map((call) => [call.url, call.body])).toEqual([
      ['/api/triage/ceiling', { mode: 'STOPPED' }],
    ])
    expect(await ceilingButton('Stopped')).toBeTruthy()
    await waitFor(() =>
      expect(screen.getAllByText('Applies: Stopped, capped by the ceiling')).toHaveLength(3),
    )
    // The stored modes are what they were.
    expect(await modeButton('Globex', 'Review')).toBeTruthy()
    expect(await screen.findByText('Ceiling: Automatic to Stopped')).toBeTruthy()
  })

  it('caps only the organizations above the ceiling', async () => {
    renderModes('SUPPORT')

    await choose(ceilingButton('Automatic'), 'Review')

    await waitFor(() =>
      expect(screen.getAllByText('Applies: Review, capped by the ceiling')).toHaveLength(1),
    )
    expect(screen.getByText('Applies: Review')).toBeTruthy()
    expect(screen.getByText('Applies: Shadow')).toBeTruthy()
  })

  it('shows how review and automatic are doing per organization and prompt version', async () => {
    renderModes('SUPPORT')

    const globex = await rowOf('Globex')
    expect(await globex.findByText('Prompt 3f9c2a71b0de')).toBeTruthy()
    expect(globex.getByText('Approved 3, corrected 1, dismissed 1.')).toBeTruthy()
    expect(globex.getByText('Corrections: 25% of those approved or corrected.')).toBeTruthy()
    expect(globex.getByText('Without a review reason: 2 of 3 approved unchanged.')).toBeTruthy()
    // The second version is its own block: its numbers are not added to the first's.
    expect(globex.getByText('Prompt a8acc4b51c0f')).toBeTruthy()
    expect(globex.getByText('Approved 0, corrected 2, dismissed 0.')).toBeTruthy()
    expect(globex.getByText('Corrections: 100% of those approved or corrected.')).toBeTruthy()
    const acme = await rowOf('Acme Corp')
    expect(await acme.findByText('Applied 9, overridden 2.')).toBeTruthy()
    expect(acme.getByText('No proposal decided yet.')).toBeTruthy()
  })

  it('says in words that an organization has no proposal decided, applied or kept in shadow, and shows no zero', async () => {
    renderModes('SUPPORT')

    const initech = await rowOf('Initech')

    expect(
      await initech.findByText('No proposal has been decided, applied or kept in shadow yet.'),
    ).toBeTruthy()
    expect(initech.queryByText(/\b0\b/)).toBeNull()
    expect(initech.queryByText(/%/)).toBeNull()
  })

  it('shows the agreement of the shadow proposals per field, and the ones not compared yet in words', async () => {
    const world = seeded()
    world.numbers.items[2]!.versions = [
      promptVersionNumbers({
        promptVersion: '3f9c2a71b0de',
        shadow: {
          proposals: 5,
          compared: 4,
          notComparedYet: 1,
          categoryAgreement: 0.75,
          priorityAgreement: 0.5,
          teamAgreement: 1,
          priorityOffByOneStep: 1,
          withReviewReason: 2,
        },
      }),
      promptVersionNumbers({
        promptVersion: 'a8acc4b51c0f',
        shadow: {
          proposals: 2,
          compared: 0,
          notComparedYet: 2,
          categoryAgreement: null,
          priorityAgreement: null,
          teamAgreement: null,
          priorityOffByOneStep: 0,
          withReviewReason: 0,
        },
      }),
    ]
    renderModes('SUPPORT', world)

    const initech = await rowOf('Initech')

    expect(await initech.findByText('Kept 5, compared 4, not compared yet 1.')).toBeTruthy()
    expect(initech.getByText('Agreement: category 75%, priority 50%, team 100%.')).toBeTruthy()
    expect(initech.getByText('Priority off by one step: 1 of 4 compared.')).toBeTruthy()
    expect(initech.getByText('With a review reason: 2 of 5.')).toBeTruthy()
    // A version with nothing compared has no share: not 0%, and not a miss.
    expect(initech.getByText('Kept 2, compared 0, not compared yet 2.')).toBeTruthy()
    expect(initech.getByText('Agreement: nothing compared yet.')).toBeTruthy()
    expect(initech.queryByText(/\b0%/)).toBeNull()
  })

  it('says no proposal was kept in shadow where a version has none', async () => {
    renderModes('SUPPORT')

    const globex = await rowOf('Globex')

    expect((await globex.findAllByText('No proposal kept in shadow yet.')).length).toBe(2)
  })

  it('says no share when nothing was approved or corrected', async () => {
    const world = seeded()
    world.numbers.items[1]!.versions = [
      promptVersionNumbers({
        review: {
          approved: 0,
          corrected: 0,
          dismissed: 2,
          correctionShare: null,
          decidedWithoutReviewReason: 0,
          approvedWithoutReviewReason: 0,
        },
      }),
    ]
    renderModes('SUPPORT', world)

    const globex = await rowOf('Globex')

    expect(await globex.findByText('Approved 0, corrected 0, dismissed 2.')).toBeTruthy()
    expect(globex.getByText('Corrections: none approved or corrected yet.')).toBeTruthy()
    expect(globex.queryByText(/%/)).toBeNull()
  })

  it('keeps the modes working when the numbers cannot be loaded', async () => {
    renderModes('SUPPORT', seeded(), { numbers: () => problem('internal', 500) })

    const globex = await rowOf('Globex')
    expect(await globex.findByText('The numbers could not be loaded.')).toBeTruthy()
    expect(await modeButton('Globex', 'Review')).toBeTruthy()
  })

  it('lists the history with who changed what and when', async () => {
    renderModes('SUPPORT')

    const history = within(await screen.findByRole('region', { name: 'History' }))

    expect(await history.findByText('Globex: Automatic to Review')).toBeTruthy()
    expect(history.getByText('By Ivy Ingram')).toBeTruthy()
    expect(history.getByText('1 change')).toBeTruthy()
  })

  it('says when nothing was changed yet', async () => {
    renderModes('SUPPORT', { ...seeded(), changes: [] })

    expect(await screen.findByText('No mode has been changed yet')).toBeTruthy()
  })

  it('says why a change was not saved and leaves the mode as it was', async () => {
    renderModes('SUPPORT', seeded(), { change: () => problem('triage/not-found', 404) })

    await choose(modeButton('Globex', 'Review'), 'Automatic')

    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByRole('alert').textContent).toContain(
      'Globex: the triage mode was not saved.',
    )
    expect(await modeButton('Globex', 'Review')).toBeTruthy()
  })

  it('says why a ceiling was not saved and leaves it as it was', async () => {
    renderModes('SUPPORT', seeded(), { ceiling: () => problem('triage/not-found', 404) })

    await choose(ceilingButton('Automatic'), 'Stopped')

    expect((await screen.findByRole('alert')).textContent).toContain(
      'The triage ceiling was not saved.',
    )
    expect(await ceilingButton('Automatic')).toBeTruthy()
  })

  it('sends nothing for a choice of the mode an organization already has', async () => {
    const { calls } = renderModes('SUPPORT')

    await choose(modeButton('Globex', 'Review'), 'Review')

    expect(puts(calls)).toHaveLength(0)
  })

  it('shows a customer the not-found page and sends no triage request', async () => {
    const { calls } = renderModes('USER')

    expect(await screen.findByText('Page not found')).toBeTruthy()
    expect(calls.some((call) => call.url.includes('/triage'))).toBe(false)
  })

  it('reads in Polish', async () => {
    await i18n.changeLanguage('pl')
    renderModes('SUPPORT', seeded(), { language: 'pl' })

    expect(await screen.findByRole('heading', { level: 1, name: 'Tryby triażu' })).toBeTruthy()
    expect(
      await screen.findByRole('button', { name: 'Tryb triażu organizacji Globex, Przegląd' }),
    ).toBeTruthy()
    expect(await screen.findByRole('button', { name: 'Pułap triażu, Automatyczny' })).toBeTruthy()
    // The numbers and a history entry, which hold the plural forms and the date.
    const control = await screen.findByRole('button', { name: /^Tryb triażu organizacji Globex,/ })
    const globex = within(control.closest('[role="row"]') as HTMLElement)
    expect(await globex.findByText('Prompt 3f9c2a71b0de')).toBeTruthy()
    expect(globex.getByText('Zatwierdzone: 3, poprawione: 1, odrzucone: 1.')).toBeTruthy()
    expect(globex.getByText('Poprawki: 25% spośród zatwierdzonych i poprawionych.')).toBeTruthy()
    const history = within(await screen.findByRole('region', { name: 'Historia' }))
    expect(await history.findByText('Globex: Automatyczny na Przegląd')).toBeTruthy()
    expect(history.getByText('Zmienił(a): Ivy Ingram')).toBeTruthy()
  })
})
