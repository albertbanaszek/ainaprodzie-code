import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router'
import { SessionGate } from '../../features/auth/session-gate.tsx'
import i18n from '../../i18n/index.ts'
import { jsonResponse, renderRoutes, stubFetch } from '../../test/harness.tsx'
import { AppShell } from './app-shell.tsx'
import { Provider } from './provider.tsx'

const SESSION = {
  id: '00000000-0000-0000-0000-000000000001',
  email: 'jane@example.com',
  displayName: 'Jane Doe',
  roles: ['SUPPORT'],
  language: 'en',
}

const UNAUTHENTICATED = () =>
  jsonResponse({ type: 'https://retrofit.app/problems/auth/unauthenticated', status: 401 }, 401)

// jsdom matches no media query, so the shell renders its narrow header unless a
// test widens the window: every query then matches, as from `xl` up.
function wideWindow() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: true,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  }))
}

const openAccountMenu = async () =>
  userEvent.click(await screen.findByRole('button', { name: 'Account: Jane Doe' }))

function LocationProbe() {
  return <p data-testid="location">{useLocation().pathname}</p>
}

const ROUTES = [
  {
    path: '/',
    element: (
      <SessionGate>
        <AppShell />
      </SessionGate>
    ),
  },
  {
    path: '/settings',
    element: (
      <SessionGate>
        <AppShell />
      </SessionGate>
    ),
  },
  { path: '/login', element: <LocationProbe /> },
]

describe('AppShell', () => {
  afterEach(async () => {
    vi.unstubAllGlobals()
    await i18n.changeLanguage('en')
  })

  it('shows the user in the header of a wide window and logs out to /login', async () => {
    wideWindow()
    let signedIn = true
    const calls = stubFetch([
      [
        '/api/auth/logout',
        () => {
          signedIn = false
          return new Response(null, { status: 204 })
        },
      ],
      ['/api/auth/session', () => (signedIn ? jsonResponse(SESSION) : UNAUTHENTICATED())],
    ])

    renderRoutes(ROUTES, '/')

    expect(await screen.findByText('Jane Doe')).toBeTruthy()
    expect(screen.getByText('Support staff')).toBeTruthy()
    expect(screen.getByText('jane@example.com')).toBeTruthy()

    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }))

    expect((await screen.findByTestId('location')).textContent).toBe('/login')
    expect(
      calls.some((call) => call.method === 'POST' && call.url.endsWith('/api/auth/logout')),
    ).toBe(true)
  })

  it('skips past the header to the page from the first Tab stop', async () => {
    stubFetch([['/api/auth/session', () => jsonResponse(SESSION)]])

    renderRoutes(ROUTES, '/')
    await screen.findByText('Jane Doe')

    await userEvent.tab()
    const skip = screen.getByRole('link', { name: 'Skip to main content' })
    expect(document.activeElement).toBe(skip)
    await userEvent.keyboard('{Enter}')
    expect(document.activeElement).toBe(screen.getByRole('main'))
  })

  it('switches to Polish, tells the server and stays Polish through the session refetch', async () => {
    let language = 'en'
    const calls = stubFetch([
      [
        '/api/auth/language',
        () => {
          language = 'pl'
          return new Response(null, { status: 204 })
        },
      ],
      ['/api/auth/session', () => jsonResponse({ ...SESSION, language })],
    ])

    renderRoutes(ROUTES, '/')

    await openAccountMenu()
    await userEvent.click(await screen.findByRole('button', { name: 'Polski' }))

    expect(screen.getByRole('button', { name: 'Wyloguj się' })).toBeTruthy()
    const put = () => calls.findIndex((call) => call.url.endsWith('/api/auth/language'))
    await waitFor(() => expect(put()).toBeGreaterThanOrEqual(0))
    expect(calls[put()]).toMatchObject({ method: 'PUT', body: { language: 'pl' } })
    await waitFor(() =>
      expect(calls.slice(put() + 1).some((call) => call.url.endsWith('/api/auth/session'))).toBe(
        true,
      ),
    )
    // The refetch has landed; give any language sync a turn to run.
    await new Promise((resolve) => setTimeout(resolve, 0))
    expect(screen.getByRole('button', { name: 'Wyloguj się' })).toBeTruthy()
    expect(i18n.resolvedLanguage).toBe('pl')
    expect(document.documentElement.lang).toBe('pl')
  })

  it('opens who is signed in, the language and Sign out from the account menu', async () => {
    let signedIn = true
    stubFetch([
      [
        '/api/auth/logout',
        () => {
          signedIn = false
          return new Response(null, { status: 204 })
        },
      ],
      ['/api/auth/session', () => (signedIn ? jsonResponse(SESSION) : UNAUTHENTICATED())],
    ])

    renderRoutes(ROUTES, '/')

    expect(await screen.findByRole('button', { name: 'Account: Jane Doe' })).toBeTruthy()
    expect(screen.queryByText('jane@example.com')).toBeNull()
    expect(screen.queryByRole('button', { name: 'Sign out' })).toBeNull()

    await openAccountMenu()

    const menu = await screen.findByRole('dialog', { name: /Jane Doe/ })
    expect(within(menu).getByText('jane@example.com')).toBeTruthy()
    expect(within(menu).getByRole('group', { name: 'Language' })).toBeTruthy()
    await userEvent.click(within(menu).getByRole('button', { name: 'Sign out' }))

    expect((await screen.findByTestId('location')).textContent).toBe('/login')
  })

  it('shows the support user their team under the email line', async () => {
    stubFetch([
      ['/api/auth/session', () => jsonResponse(SESSION)],
      [
        '/api/teams',
        () =>
          jsonResponse([
            {
              id: '00000000-0000-0000-0000-00000000c001',
              name: 'Billing',
              description: 'Invoices',
              member: true,
            },
            {
              id: '00000000-0000-0000-0000-00000000c002',
              name: 'Identity',
              description: 'Logins',
              member: false,
            },
          ]),
      ],
    ])

    renderRoutes(ROUTES, '/')

    await openAccountMenu()
    expect(await screen.findByText('Team: Billing')).toBeTruthy()
    expect(screen.getByText('jane@example.com')).toBeTruthy()
  })

  it('links the product name home and names the service and API version under the page', async () => {
    stubFetch([
      ['/api/auth/session', () => jsonResponse(SESSION)],
      ['/api/meta', () => jsonResponse({ service: 'retrofit', apiVersion: '0.0.1-SNAPSHOT' })],
    ])

    renderRoutes(ROUTES, '/')

    const home = await screen.findByRole('link', { name: 'Retrofit' })
    expect(home.getAttribute('href')).toBe('/')
    expect(await screen.findByText('retrofit · API 0.0.1-SNAPSHOT')).toBeTruthy()
  })

  describe('review queue tab', () => {
    const awaiting = (awaitingReview: number) => () => jsonResponse({ awaitingReview, failed: 0 })

    it('shows support staff a third tab with the number of proposals awaiting review in its name', async () => {
      stubFetch([
        ['/api/auth/session', () => jsonResponse(SESSION)],
        ['/api/triage/counts', awaiting(3)],
      ])

      renderRoutes(ROUTES, '/')

      const navigation = await screen.findByRole('navigation', { name: 'Main navigation' })
      const tab = await within(navigation).findByRole('link', {
        name: 'Review queue, 3 proposals awaiting review',
      })
      expect(tab.getAttribute('href')).toBe('/review-queue')
      expect(tab.getAttribute('aria-current')).toBeNull()
      expect(
        within(navigation)
          .getAllByRole('link')
          .map((link) => link.getAttribute('href')),
      ).toEqual(['/', '/knowledge', '/review-queue'])
    })

    it('says a single proposal in the singular', async () => {
      stubFetch([
        ['/api/auth/session', () => jsonResponse(SESSION)],
        ['/api/triage/counts', awaiting(1)],
      ])

      renderRoutes(ROUTES, '/')

      expect(
        await screen.findByRole('link', { name: 'Review queue, 1 proposal awaiting review' }),
      ).toBeTruthy()
    })

    it('shows no number when nothing awaits review, or before the count is known', async () => {
      stubFetch([
        ['/api/auth/session', () => jsonResponse(SESSION)],
        ['/api/triage/counts', awaiting(0)],
      ])

      renderRoutes(ROUTES, '/')

      const tab = await screen.findByRole('link', { name: 'Review queue' })
      await waitFor(() => expect(tab.textContent).toBe('Review'))
    })

    it('marks the tab current on the review queue', async () => {
      stubFetch([
        ['/api/auth/session', () => jsonResponse(SESSION)],
        ['/api/triage/counts', awaiting(0)],
      ])

      renderRoutes([{ path: '/review-queue', element: <AppShell /> }], '/review-queue')

      expect(
        (await screen.findByRole('link', { name: 'Review queue' })).getAttribute('aria-current'),
      ).toBe('page')
    })

    it('keeps the review queue tab current on the triage modes page, so the phone row keeps its three tabs', async () => {
      stubFetch([
        ['/api/auth/session', () => jsonResponse(SESSION)],
        ['/api/triage/counts', awaiting(0)],
      ])

      renderRoutes([{ path: '/triage-modes', element: <AppShell /> }], '/triage-modes')

      const navigation = await screen.findByRole('navigation', { name: 'Main navigation' })
      expect(
        (await within(navigation).findByRole('link', { name: 'Review queue' })).getAttribute(
          'aria-current',
        ),
      ).toBe('page')
      expect(within(navigation).getAllByRole('link')).toHaveLength(3)
    })

    it('reads in Polish', async () => {
      await i18n.changeLanguage('pl')
      stubFetch([
        ['/api/auth/session', () => jsonResponse({ ...SESSION, language: 'pl' })],
        ['/api/triage/counts', awaiting(5)],
      ])

      renderRoutes(ROUTES, '/')

      expect(
        await screen.findByRole('link', {
          name: 'Kolejka przeglądu, 5 propozycji czeka na przegląd',
        }),
      ).toBeTruthy()
    })

    it('gives a customer no tab and sends no triage request', async () => {
      const calls = stubFetch([
        ['/api/auth/session', () => jsonResponse({ ...SESSION, roles: ['USER'] })],
        ['/api/triage/counts', awaiting(3)],
      ])

      renderRoutes(ROUTES, '/')

      const navigation = await screen.findByRole('navigation', { name: 'Main navigation' })
      expect(within(navigation).getAllByRole('link')).toHaveLength(2)
      await new Promise((resolve) => setTimeout(resolve, 50))
      expect(screen.queryByRole('link', { name: /Review queue/ })).toBeNull()
      expect(calls.some((call) => call.url.includes('/triage'))).toBe(false)
    })
  })

  it('names the current section in its navigation', async () => {
    stubFetch([['/api/auth/session', () => jsonResponse(SESSION)]])

    renderRoutes(ROUTES, '/')

    const navigation = await screen.findByRole('navigation', { name: 'Main navigation' })
    const tickets = within(navigation).getByRole('link', { name: 'Tickets' })
    const knowledge = within(navigation).getByRole('link', { name: 'Knowledge base' })
    expect(tickets.getAttribute('href')).toBe('/')
    expect(tickets.getAttribute('aria-current')).toBe('page')
    expect(knowledge.getAttribute('href')).toBe('/knowledge')
    expect(knowledge.getAttribute('aria-current')).toBeNull()
  })

  it('says why a failed sign-out kept the user signed in', async () => {
    wideWindow()
    stubFetch([
      ['/api/auth/logout', () => jsonResponse({ title: 'Boom', status: 500 }, 500)],
      ['/api/auth/session', () => jsonResponse(SESSION)],
    ])

    renderRoutes(ROUTES, '/')

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }))

    expect((await within(screen.getByRole('banner')).findByRole('alert')).textContent).toBe(
      'Something went wrong. Please try again.',
    )
    expect(screen.getByRole('button', { name: 'Sign out' }).hasAttribute('disabled')).toBe(false)
  })

  it('closes the chat covering the page when the header opens another page', async () => {
    stubFetch([['/api/auth/session', () => jsonResponse(SESSION)]])
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    const routes = [
      {
        path: '/',
        element: (
          <SessionGate>
            <AppShell />
          </SessionGate>
        ),
        children: [
          { index: true, element: <p>Ticket list</p> },
          { path: 'knowledge', element: <p>Knowledge page</p> },
        ],
      },
    ]
    render(
      <Provider>
        <QueryClientProvider client={queryClient}>
          <RouterProvider router={createMemoryRouter(routes, { initialEntries: ['/'] })} />
        </QueryClientProvider>
      </Provider>,
    )

    const toggle = await screen.findByRole('button', { name: 'Chat' })
    await userEvent.click(toggle)
    expect(toggle.getAttribute('aria-expanded')).toBe('true')

    await userEvent.click(screen.getByRole('link', { name: 'Knowledge base' }))

    expect(await screen.findByText('Knowledge page')).toBeTruthy()
    expect(toggle.getAttribute('aria-expanded')).toBe('false')
  })

  it('drops every cached query on logout so the next account starts from nothing', async () => {
    wideWindow()
    let signedIn = true
    stubFetch([
      [
        '/api/auth/logout',
        () => {
          signedIn = false
          return new Response(null, { status: 204 })
        },
      ],
      ['/api/auth/session', () => (signedIn ? jsonResponse(SESSION) : UNAUTHENTICATED())],
    ])
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    queryClient.setQueryData(['meta'], { service: 'retrofit', apiVersion: '0.0.1-SNAPSHOT' })
    render(
      <Provider>
        <QueryClientProvider client={queryClient}>
          <RouterProvider router={createMemoryRouter(ROUTES, { initialEntries: ['/'] })} />
        </QueryClientProvider>
      </Provider>,
    )

    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }))

    expect((await screen.findByTestId('location')).textContent).toBe('/login')
    await waitFor(() => expect(queryClient.getQueryCache().getAll()).toEqual([]))
  })

  it('shows support staff the Settings link in a wide header, latched on /settings', async () => {
    wideWindow()
    stubFetch([['/api/auth/session', () => jsonResponse(SESSION)]])
    const router = renderRoutes(ROUTES, '/')

    const link = await screen.findByRole('link', { name: 'Settings' })
    expect(link.getAttribute('href')).toBe('/settings')
    expect(link.getAttribute('aria-current')).toBeNull()

    await router.navigate('/settings')

    await waitFor(() =>
      expect(screen.getByRole('link', { name: 'Settings' }).getAttribute('aria-current')).toBe(
        'page',
      ),
    )
  })

  it('opens the settings from the account menu and closes the menu', async () => {
    stubFetch([['/api/auth/session', () => jsonResponse(SESSION)]])
    const router = renderRoutes(ROUTES, '/')

    await openAccountMenu()
    const menu = await screen.findByRole('dialog', { name: /Jane Doe/ })
    await userEvent.click(within(menu).getByRole('link', { name: 'Settings' }))

    expect(router.state.location.pathname).toBe('/settings')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /Jane Doe/ })).toBeNull())
    await openAccountMenu()
    expect(
      within(await screen.findByRole('dialog', { name: /Jane Doe/ }))
        .getByRole('link', { name: 'Settings' })
        .getAttribute('aria-current'),
    ).toBe('page')
  })

  it('shows a customer no Settings link, in the header or the account menu', async () => {
    const customer = { ...SESSION, roles: ['USER'] }
    stubFetch([['/api/auth/session', () => jsonResponse(customer)]])

    renderRoutes(ROUTES, '/')
    await openAccountMenu()
    await screen.findByRole('dialog', { name: /Jane Doe/ })

    expect(screen.queryByRole('link', { name: 'Settings' })).toBeNull()
  })

  it('shows a customer no Settings link in a wide header', async () => {
    wideWindow()
    stubFetch([['/api/auth/session', () => jsonResponse({ ...SESSION, roles: ['USER'] })]])

    renderRoutes(ROUTES, '/')
    await screen.findByRole('button', { name: 'Sign out' })

    expect(screen.queryByRole('link', { name: 'Settings' })).toBeNull()
  })
})
