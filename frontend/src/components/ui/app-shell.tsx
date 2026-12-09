import { useEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { Box, Button, Flex, Link, SkipNavLink, Text, useBreakpointValue } from '@chakra-ui/react'
import { useQueryClient } from '@tanstack/react-query'
import { Outlet, Link as RouterLink, useLocation, useNavigate } from 'react-router'
import { useTranslation } from 'react-i18next'
import { fallbackErrorKey } from '../../api/errors.ts'
import { useChangeLanguage, useLogout, useSession } from '../../features/auth/use-auth.ts'
import { CHAT_PANEL_ID, ChatPanel } from '../../features/chat/chat-panel.tsx'
import { CHAT_INPUT_ID, CHAT_SHORTCUT, isChatShortcut } from '../../features/chat/chat-shortcut.ts'
import { ServiceFooter } from '../../features/meta/service-footer.tsx'
import { useTriageCounts } from '../../features/triage/use-review-queue.ts'
import type { AppLanguage } from '../../i18n/index.ts'
import { AccountMenu, AccountSummary } from './account-menu.tsx'
import { Lamp } from './lamp.tsx'
import { LanguageSelector } from './language-selector.tsx'
import { ProblemText } from './problem-text.tsx'

const MAIN_ID = 'main-content'

/**
 * The signed-in frame: app name, navigation, the chat toggle, language switch,
 * who is signed in and the way out (the last three behind the account menu
 * below `xl`, as the wordmark and the mono buttons leave them no room at 1024px), over a centred content column and the chat panel (chat ADR
 * 0006). The page scrolls inside the main column, so the panel keeps its
 * height beside it. Mounted inside `SessionGate`, so the session is always
 * present by the time it renders.
 */
export function AppShell() {
  const { t } = useTranslation('common')
  const { t: tChat } = useTranslation('chat')
  const [chatOpen, setChatOpen] = useState(false)
  const chatToggle = useRef<HTMLButtonElement>(null)
  const mainRef = useRef<HTMLElement>(null)
  // Below `lg` the panel covers the page: the page is inert behind it, and
  // following a link closes it to show the ticket.
  const chatCoversPage = useBreakpointValue({ base: true, lg: false }) ?? true
  // Read on the first render, so a wide window never paints the narrow header first.
  const wide = useBreakpointValue({ base: false, xl: true }, { ssr: false }) ?? false
  const phone = useBreakpointValue({ base: true, md: false }, { ssr: false }) ?? true
  const navigate = useNavigate()
  const { pathname } = useLocation()
  // Where the panel covers the page, any way to another page (the header's
  // links, Back) closes it, or the new page would open unseen behind it.
  const [shownPath, setShownPath] = useState(pathname)
  if (pathname !== shownPath) {
    setShownPath(pathname)
    if (chatCoversPage) setChatOpen(false)
  }
  // Ctrl+K (⌘K on a Mac) opens the chat with focus in the question box, brings
  // the focus back to the box from the page, and from the box closes the chat.
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (!isChatShortcut(event)) return
      event.preventDefault()
      const input = document.getElementById(CHAT_INPUT_ID)
      if (!chatOpen) {
        setChatOpen(true)
      } else if (input !== null && document.activeElement === input) {
        setChatOpen(false)
        chatToggle.current?.focus()
      } else {
        input?.focus()
      }
    }
    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [chatOpen])
  const queryClient = useQueryClient()
  const user = useSession().data
  const logout = useLogout()
  const changeLanguage = useChangeLanguage()

  if (!user) return null
  const support = user.roles.includes('SUPPORT')
  const onSettings = pathname === '/settings'

  // Navigate before clearing: a cleared cache under the still-mounted gate
  // would refetch the session and race the redirect.
  const onLogout = () =>
    logout.mutate(undefined, {
      onSuccess: () => {
        void navigate('/login', { replace: true })
        queryClient.clear()
      },
    })

  const onLanguageChange = (language: AppLanguage) => changeLanguage.mutate(language)
  const logoutError = logout.error ? t(fallbackErrorKey(logout.error)) : undefined

  const closeChat = () => {
    setChatOpen(false)
    chatToggle.current?.focus()
  }

  // The page stops being inert only once the panel's close is rendered, and
  // focus can only move to it then.
  const followChatLink = () => {
    if (!chatCoversPage) return
    flushSync(() => setChatOpen(false))
    mainRef.current?.focus({ preventScroll: true })
  }

  return (
    <Flex data-app-shell="" direction="column" h="100dvh" bg="bg">
      {/* The first Tab stop: past the header to the page, without a change of URL. */}
      <SkipNavLink
        id={MAIN_ID}
        onClick={(event) => {
          event.preventDefault()
          document.getElementById(MAIN_ID)?.focus()
        }}
        zIndex="skipNav"
        color="fg"
        fontSize="14px"
        fontWeight="semibold"
        borderWidth="ink"
        borderColor="border.control"
        borderRadius="control"
        px="16px"
        boxShadow="raised"
        _focusVisible={{
          outline: '2px solid',
          outlineColor: 'accent.focusRing',
          outlineOffset: '2px',
        }}
      >
        {t('shell.skipToContent')}
      </SkipNavLink>
      <Box
        as="header"
        flexShrink="0"
        bg="bg"
        borderBottomWidth="ink"
        borderColor="border.control"
        px={{ base: '16px', sm: '24px' }}
        pt="10px"
        pb={phone ? '4px' : '10px'}
      >
        <Flex align="center" gap={{ base: '8px', sm: '16px' }}>
          {/* The product name never gives way: the account button truncates the user's name first. */}
          <Text
            fontFamily="heading"
            fontSize={{ base: '26px', sm: '30px' }}
            lineHeight="1"
            textTransform="uppercase"
            letterSpacing="0.01em"
            flexShrink="0"
          >
            <Link
              asChild
              color="fg"
              gap="10px"
              borderRadius="control"
              _hover={{ textDecoration: 'none' }}
              _focusVisible={{ outline: '2px solid', outlineColor: 'accent.focusRing' }}
            >
              <RouterLink to="/">
                {/* The course's mark: three lamps, one of each signal. */}
                <Flex as="span" gap="3px" aria-hidden="true">
                  <Lamp tone="red" size="8px" />
                  <Lamp tone="amber" size="8px" />
                  <Lamp tone="green" size="8px" />
                </Flex>
                {t('app.name')}
              </RouterLink>
            </Link>
          </Text>
          {!phone && <MainNav />}
          <Button
            ref={chatToggle}
            type="button"
            variant="outline"
            // A size smaller on a phone, so the bar keeps its room for the account button.
            size={{ base: 'xs', sm: 'sm' }}
            flexShrink="0"
            ms="auto"
            // Open, it stays pressed into its shadow, a switch latched on.
            _expanded={{ bg: 'bg.muted', transform: 'translate(3px, 3px)', boxShadow: 'none' }}
            aria-expanded={chatOpen}
            aria-controls={CHAT_PANEL_ID}
            aria-keyshortcuts={CHAT_SHORTCUT.keys}
            onClick={() => setChatOpen((open) => !open)}
          >
            {tChat('toggle')}
            {/* For the eye, from `lg` where the header has room; `aria-keyshortcuts` says it to a screen reader. */}
            <Text
              as="kbd"
              aria-hidden="true"
              display={{ base: 'none', lg: 'inline' }}
              fontFamily="inherit"
              fontSize="12px"
              fontWeight="normal"
              color="fg.muted"
            >
              {CHAT_SHORTCUT.label}
            </Text>
          </Button>
          {wide ? (
            <>
              {support && (
                <Button
                  asChild
                  variant="outline"
                  size="sm"
                  flexShrink="0"
                  // Open, it stays pressed into its shadow like the chat toggle.
                  _currentPage={{
                    bg: 'bg.muted',
                    transform: 'translate(3px, 3px)',
                    boxShadow: 'none',
                  }}
                >
                  <RouterLink to="/settings" aria-current={onSettings ? 'page' : undefined}>
                    {tChat('settings.link')}
                  </RouterLink>
                </Button>
              )}
              <Box flexShrink="0">
                <LanguageSelector onLanguageChange={onLanguageChange} />
              </Box>
              <AccountSummary user={user} align="end" />
              <Button
                type="button"
                variant="outline"
                size="sm"
                flexShrink="0"
                disabled={logout.isPending}
                onClick={onLogout}
              >
                {t('shell.logout')}
              </Button>
            </>
          ) : (
            <AccountMenu
              user={user}
              settings={support ? { current: onSettings } : undefined}
              onLanguageChange={onLanguageChange}
              onLogout={onLogout}
              logoutPending={logout.isPending}
              logoutError={logoutError}
            />
          )}
        </Flex>
        {wide && <ProblemText error={logoutError} />}
        {/* On a phone the navigation takes its own row, after the bar in the DOM as on screen. */}
        {phone && <MainNav fill />}
      </Box>
      <Flex flex="1" minH="0" position="relative">
        <ChatPanel open={chatOpen} onClose={closeChat} onFollowLink={followChatLink} />
        {/* Positioned, so absolutely placed content (a visually hidden header) scrolls with it rather than stretching the page. */}
        <Box
          as="main"
          id={MAIN_ID}
          ref={mainRef}
          tabIndex={-1}
          inert={chatOpen && chatCoversPage}
          flex="1"
          minW="0"
          overflowY="auto"
          scrollbarGutter="stable"
          position="relative"
          // Focus lands here after a chat link opens a page; the region itself is not a control.
          _focus={{ outline: 'none' }}
        >
          <Box
            maxW="1200px"
            mx="auto"
            px={{ base: '16px', sm: '24px' }}
            py={{ base: '20px', sm: '28px' }}
          >
            <Outlet />
            <ServiceFooter />
          </Box>
        </Box>
      </Flex>
    </Flex>
  )
}

/**
 * The app's sections as tabs: tickets (the list, a ticket, a new ticket), the knowledge base
 * and, for support staff, the review queue, which carries the number of proposals awaiting
 * review once there are any and whose section holds the triage modes page, linked from the queue's
 * header, so the phone's row keeps its three tabs. A section's own pages keep its tab current. On a phone (`fill`) the
 * tabs share the row's width.
 */
function MainNav(props: { fill?: boolean }) {
  const { t } = useTranslation('common')
  const { t: tKnowledge } = useTranslation('knowledge')
  const { t: tTriage } = useTranslation('triage')
  const { pathname } = useLocation()
  const user = useSession().data
  const support = user?.roles.includes('SUPPORT') === true
  const awaitingReview = useTriageCounts(user?.id ?? '', support).data?.awaitingReview ?? 0
  const sections = [
    {
      to: '/',
      label: t('tickets.title'),
      current: pathname === '/' || pathname.startsWith('/tickets/'),
    },
    {
      to: '/knowledge',
      label: tKnowledge('nav'),
      current: pathname === '/knowledge' || pathname.startsWith('/knowledge/'),
    },
    ...(support
      ? [
          {
            to: '/review-queue',
            label: tTriage('nav.title'),
            // The tab is short for the phone's row; its name is the page's.
            name:
              awaitingReview > 0
                ? tTriage('nav.label', { count: awaitingReview })
                : tTriage('nav.empty'),
            current: pathname === '/review-queue' || pathname === '/triage-modes',
            count: awaitingReview,
          },
        ]
      : []),
  ]
  return (
    // The tabs reach down to the header's bottom edge (on a wide header through
    // its padding as well), so the current one's bar stands on that edge
    // whatever height the header takes.
    <Flex
      as="nav"
      aria-label={t('shell.navigation')}
      flexShrink="0"
      alignSelf="stretch"
      gap="4px"
      mt={props.fill ? '4px' : '-12px'}
      mb={props.fill ? '-4px' : '-12px'}
    >
      {sections.map((section) => (
        <Flex
          key={section.to}
          align="center"
          position="relative"
          flex={props.fill ? '1' : undefined}
          // The current tab is told by structure, not by a fill that washes out
          // on a projector: a 2px Ink bar under its label, over the header's edge.
          css={{
            '&:has([aria-current="page"])::after': {
              content: '""',
              position: 'absolute',
              insetX: '16px',
              bottom: '-1px',
              h: '2px',
              bg: 'fg',
            },
          }}
        >
          <Button
            asChild
            variant="ghost"
            flex="1"
            color="fg.muted"
            borderRadius="control"
            // Smaller and closer on a phone for support staff, whose three tabs share a row of 288px at 320.
            fontSize={sections.length > 2 ? { base: '11px', sm: '14px' } : '14px'}
            px={sections.length > 2 ? { base: '6px', sm: undefined } : undefined}
            fontWeight="semibold"
            _currentPage={{ color: 'fg' }}
          >
            <RouterLink
              to={section.to}
              aria-current={section.current ? 'page' : undefined}
              aria-label={section.name}
            >
              {section.label}
              {section.count ? (
                // Said by the link's name, not twice; the figure stays in the tab's colour, semibold.
                <Text
                  as="span"
                  aria-hidden="true"
                  fontFamily="mono"
                  fontSize="12px"
                  fontVariantNumeric="tabular-nums"
                >
                  {section.count}
                </Text>
              ) : null}
            </RouterLink>
          </Button>
        </Flex>
      ))}
    </Flex>
  )
}
