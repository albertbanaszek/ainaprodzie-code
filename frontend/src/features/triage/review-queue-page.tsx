import { useEffect, useId, useState } from 'react'
import { Box, Button, Flex, Text, VisuallyHidden } from '@chakra-ui/react'
import { Link as RouterLink, useSearchParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { fallbackErrorKey } from '../../api/errors.ts'
import { EmptyState } from '../../components/ui/empty-state.tsx'
import { FieldLabel } from '../../components/ui/field-label.tsx'
import { FieldSelect } from '../../components/ui/form-field.tsx'
import { PageHeader } from '../../components/ui/page-header.tsx'
import { Pager } from '../../components/ui/pager.tsx'
import { lastPageOf } from '../../components/ui/paging.ts'
import { ProblemText } from '../../components/ui/problem-text.tsx'
import { RouteError } from '../../components/ui/route-error.tsx'
import { SegmentedToggle, type SegmentedOption } from '../../components/ui/segmented-toggle.tsx'
import { WindowPanel } from '../../components/ui/window-panel.tsx'
import { useSession } from '../auth/use-auth.ts'
import { useTeams } from '../organization/use-organization.ts'
import { useNow } from '../tickets/ticket-labels.ts'
import { FailedTriageEntry } from './failed-triage-entry.tsx'
import {
  ALL_TEAMS,
  parseReviewQueue,
  reviewQueueSearch,
  type ReviewQueueFilters,
  type ReviewQueueView,
} from './review-queue-filters.ts'
import { ReviewQueueEntryItem } from './review-queue-entry.tsx'
import { entryToggleId, failedEntryId } from './review-queue-ids.ts'
import type { Decision } from './triage-decisions.tsx'
import { PAGE_SIZE, useFailedTriages, useReviewQueue, useTriageCounts } from './use-review-queue.ts'

const SECTION_ID = 'review-queue-section'
const HEADING_ID = 'review-queue-heading'

/** The review queue's route: support staff only, anyone else gets the not-found page before any triage request. */
export function ReviewQueueRoute() {
  const roles = useSession().data?.roles
  return roles?.includes('SUPPORT') ? <ReviewQueuePage /> : <RouteError notFound />
}

/**
 * `/review-queue`: the triage proposals awaiting review, the one that has waited longest first,
 * and the triages that failed. The view, the proposed team and the page live in the URL. The
 * queue opens on the reader's own team. Both lists, and the counts beside them, are read again
 * every 30 seconds and after every action, with no push from the server.
 */
function ReviewQueuePage() {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const userId = useSession().data?.id ?? ''
  const teamFilterId = useId()
  const [searchParams, setSearchParams] = useSearchParams()
  const teams = useTeams(userId, true)
  const ownTeamId = teams.data?.find((team) => team.member)?.id
  const filters = parseReviewQueue(
    searchParams,
    ownTeamId,
    teams.data?.map((team) => team.id),
  )
  const awaiting = filters.view === 'awaiting'
  const counts = useTriageCounts(userId, true)
  // The reader's own team is the default, so the queue waits until it is known.
  const queue = useReviewQueue(userId, filters, awaiting && !teams.isPending)
  const failed = useFailedTriages(userId, filters.page, !awaiting)
  const active = awaiting ? queue : failed
  const now = useNow()
  const [open, setOpen] = useState<string[]>([])
  const [problem, setProblem] = useState<string>()
  const [announcement, setAnnouncement] = useState('')

  // A change of filter starts again from the first page; one that changes nothing writes nothing.
  // The entry is replaced, so browser back leaves the page rather than undoing a filter.
  const apply = (patch: Partial<ReviewQueueFilters>) => {
    const same =
      reviewQueueSearch({ ...filters, ...patch }, ownTeamId).toString() ===
      reviewQueueSearch(filters, ownTeamId).toString()
    if (same) return
    setSearchParams(reviewQueueSearch({ ...filters, page: 0, ...patch }, ownTeamId), {
      replace: true,
    })
  }

  const total = active.data?.total ?? 0
  const page = filters.page
  const lastPage = lastPageOf(total, PAGE_SIZE)
  // A page past the end, left behind by decisions that emptied it or by an old link, moves to the last.
  const pastTheEnd = active.data !== undefined && !active.isPlaceholderData && page > lastPage
  useEffect(() => {
    if (pastTheEnd) apply({ page: lastPage })
  })

  // After an entry's last action the entry goes at the next read; the focus passes to the entry
  // beside it so the keyboard keeps its place in the list, or to the list when none is left.
  const focusBeside = (references: string[], reference: string, idOf: (r: string) => string) => {
    const at = references.indexOf(reference)
    const beside = references[at + 1] ?? references[at - 1]
    document.getElementById(beside === undefined ? SECTION_ID : idOf(beside))?.focus()
  }

  const onDecided = (reference: string, decision: Decision) => {
    setAnnouncement(t(`announce.${decision}`, { reference }))
    focusBeside(
      (queue.data?.items ?? []).map((entry) => entry.ticket.reference),
      reference,
      entryToggleId,
    )
  }

  const onRetried = (reference: string) => {
    setAnnouncement(t('announce.retried', { reference }))
    focusBeside(
      (failed.data?.items ?? []).map((entry) => entry.ticket.reference),
      reference,
      failedEntryId,
    )
  }

  // The next page starts at the window's top, so a reader who paged from the bottom is brought back up to it.
  const turnPage = (to: number) => {
    apply({ page: to })
    const section = document.getElementById(SECTION_ID)
    if (section !== null && section.getBoundingClientRect().top < 0) section.scrollIntoView()
  }

  const toggle = (reference: string) =>
    setOpen((references) =>
      references.includes(reference)
        ? references.filter((candidate) => candidate !== reference)
        : [...references, reference],
    )

  const viewOptions: SegmentedOption<ReviewQueueView>[] = [
    { value: 'awaiting', label: t('views.awaiting'), count: counts.data?.awaitingReview },
    { value: 'failed', label: t('views.failed'), count: counts.data?.failed },
  ]

  const teamOptions = [
    { value: ALL_TEAMS, label: t('team.all') },
    ...(ownTeamId === undefined ? [] : [{ value: ownTeamId, label: t('team.mine') }]),
    ...(teams.data ?? [])
      .filter((team) => team.id !== ownTeamId)
      .map((team) => ({ value: team.id, label: team.name })),
  ]
  const teamName = teams.data?.find((team) => team.id === filters.teamId)?.name

  let body
  if (active.isPending) {
    body = (
      <Text role="status" color="fg.muted" textAlign="center" py="36px">
        {tCommon('loading')}
      </Text>
    )
  } else if (active.isLoadingError) {
    body = (
      <Box px={{ base: '16px', sm: '20px' }} py="16px">
        <ProblemText
          flush
          error={tCommon(fallbackErrorKey(active.error))}
          onRetry={() => void active.refetch()}
          retrying={active.isFetching}
        />
      </Box>
    )
  } else if (pastTheEnd) {
    body = null
  } else if (awaiting && queue.data?.items.length === 0) {
    body = (
      <EmptyState
        title={t('empty.awaiting.title')}
        action={
          filters.teamId === undefined ? undefined : (
            <Button variant="outline" onClick={() => apply({ teamId: undefined })}>
              {t('empty.awaiting.showAll')}
            </Button>
          )
        }
      >
        {teamName === undefined
          ? t('empty.awaiting.body')
          : t('empty.awaiting.bodyTeam', { team: teamName })}
      </EmptyState>
    )
  } else if (!awaiting && failed.data?.items.length === 0) {
    body = <EmptyState title={t('empty.failed.title')}>{t('empty.failed.body')}</EmptyState>
  } else {
    body = (
      <Box
        as="ul"
        m="0"
        p="0"
        listStyleType="none"
        aria-busy={active.isPlaceholderData}
        opacity={active.isPlaceholderData ? 0.55 : 1}
        transition="opacity 150ms ease-out"
      >
        {awaiting
          ? queue.data?.items.map((entry) => (
              <ReviewQueueEntryItem
                key={entry.ticket.reference}
                entry={entry}
                open={open.includes(entry.ticket.reference)}
                onToggle={() => toggle(entry.ticket.reference)}
                now={now}
                onDecided={(decision) => onDecided(entry.ticket.reference, decision)}
                onProblem={setProblem}
              />
            ))
          : failed.data?.items.map((entry) => (
              <FailedTriageEntry
                key={entry.ticket.reference}
                entry={entry}
                onRetried={() => onRetried(entry.ticket.reference)}
                onProblem={setProblem}
              />
            ))}
      </Box>
    )
  }

  return (
    <>
      <PageHeader
        title={t('page.title')}
        subtitle={t('page.subtitle')}
        actions={
          <Button asChild variant="outline" size="sm">
            <RouterLink to="/triage-modes">{t('modes.title')}</RouterLink>
          </Button>
        }
      />
      {/* One live region that stays mounted, so an entry going away with its action is still said. */}
      <VisuallyHidden role="status">{announcement}</VisuallyHidden>
      <WindowPanel
        as="section"
        id={SECTION_ID}
        scrollMarginTop="12px"
        tabIndex={-1}
        aria-labelledby={HEADING_ID}
        // Focused by the app when the last entry goes, not reached by Tab: a section is no control, so no ring.
        _focus={{ outline: 'none' }}
        nameId={HEADING_ID}
        wrapName
        name={t(awaiting ? 'views.awaiting' : 'views.failed')}
        meta={active.data && t(`views.count.${filters.view}`, { count: total })}
      >
        <Flex
          align="flex-end"
          gap="12px"
          wrap="wrap"
          px={{ base: '16px', sm: '20px' }}
          py="16px"
          bg="bg.subtle"
          borderBottomWidth="ink"
          borderColor="border.control"
        >
          <Box me="auto" w={{ base: 'full', sm: 'auto' }}>
            <SegmentedToggle
              label={t('views.label')}
              options={viewOptions}
              value={filters.view}
              onChange={(view) => apply({ view })}
              countLabel={(count, view) => t(`views.count.${view}`, { count })}
            />
          </Box>
          {/* The failed triages have no proposed team, so the filter belongs to the awaiting view alone. */}
          {awaiting && (
            <Flex
              align="center"
              wrap="wrap"
              columnGap="8px"
              rowGap="6px"
              flex={{ base: '1 1 290px', sm: 'none' }}
            >
              <FieldLabel htmlFor={teamFilterId} color="fg.muted" whiteSpace="nowrap">
                {t('team.label')}
              </FieldLabel>
              <Box flex={{ base: '1 1 210px', sm: 'none' }} minW="0" w={{ sm: '210px' }}>
                <FieldSelect
                  id={teamFilterId}
                  value={filters.teamId ?? ALL_TEAMS}
                  onChange={(event) =>
                    apply({
                      teamId: event.target.value === ALL_TEAMS ? undefined : event.target.value,
                    })
                  }
                >
                  {teamOptions.map((option) => (
                    <option key={option.value} value={option.value}>
                      {option.label}
                    </option>
                  ))}
                </FieldSelect>
              </Box>
            </Flex>
          )}
        </Flex>
        {problem !== undefined && (
          <Box px={{ base: '16px', sm: '20px' }} pt="16px">
            <ProblemText flush error={problem} />
          </Box>
        )}
        {body}
        {total > 0 && !pastTheEnd && (
          <Pager page={page} total={total} size={PAGE_SIZE} onPage={turnPage} />
        )}
      </WindowPanel>
    </>
  )
}
