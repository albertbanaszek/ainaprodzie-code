import { useEffect, useState } from 'react'
import { Box, Button, chakra, Flex, Text } from '@chakra-ui/react'
import { Link as RouterLink, useSearchParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { fallbackErrorKey } from '../../api/errors.ts'
import { ChoiceMenu } from '../../components/ui/choice-menu.tsx'
import { DataTable, type DataTableColumn } from '../../components/ui/data-table.tsx'
import { EmptyState } from '../../components/ui/empty-state.tsx'
import { PageHeader } from '../../components/ui/page-header.tsx'
import { Pager } from '../../components/ui/pager.tsx'
import { lastPageOf } from '../../components/ui/paging.ts'
import { ProblemText } from '../../components/ui/problem-text.tsx'
import { RouteError } from '../../components/ui/route-error.tsx'
import { WindowPanel } from '../../components/ui/window-panel.tsx'
import { activeLanguage } from '../../i18n/index.ts'
import { useSession } from '../auth/use-auth.ts'
import { page } from '../tickets/ticket-list-filters.ts'
import { formatDateTime, label } from '../tickets/ticket-labels.ts'
import { ModeNumbers } from './triage-mode-numbers.tsx'
import { MODE_KEYS } from './triage-labels.ts'
import {
  CHANGES_PAGE_SIZE,
  useChangeCeiling,
  useChangeMode,
  useModeChanges,
  useTriageModes,
  type OrganizationTriageMode,
  type TriageMode,
} from './use-triage-modes.ts'
import { useTriageNumbers } from './use-triage-numbers.ts'

const ORGANIZATIONS_ID = 'triage-modes-organizations'
const CEILING_ID = 'triage-modes-ceiling'
const HISTORY_ID = 'triage-modes-history'

/** The modes of the ladder, from the least automation to the most: an organization's and the ceiling's. */
const MODES = Object.keys(MODE_KEYS) as TriageMode[]

const MODE_NAMES = Object.fromEntries(MODES.map((mode) => [mode, MODE_KEYS[mode].name])) as Record<
  TriageMode,
  string
>

/** The triage modes' route: support staff only, anyone else gets the not-found page before any triage request. */
export function TriageModesRoute() {
  const roles = useSession().data?.roles
  return roles?.includes('SUPPORT') ? <TriageModesPage /> : <RouteError notFound />
}

interface Row {
  id: string
  organization: string
  mode: React.ReactNode
  numbers: React.ReactNode
}

const MODE_WIDTH = '320px'
const NUMBERS_WIDTH = '400px'

/** What `saving` says while the ceiling is saved; while an organization's mode is, its id. */
const SAVING_CEILING = 'ceiling'

/**
 * `/triage-modes`: the ceiling over every organization, then every organization with its triage
 * mode and the control that changes it, over the history of the changes, whose page lives in the
 * URL. A choice saves that one mode, or the ceiling, and nothing else, and the sentence under the
 * table says the result, for the eye and for a screen reader alike.
 */
function TriageModesPage() {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const userId = useSession().data?.id ?? ''
  const modes = useTriageModes(userId)
  const numbers = useTriageNumbers(userId)
  const [searchParams, setSearchParams] = useSearchParams()
  const historyPage = page(searchParams.get('page'))
  const changes = useModeChanges(userId, historyPage)
  const change = useChangeMode(userId)
  const changeCeiling = useChangeCeiling(userId)
  const [announcement, setAnnouncement] = useState('')
  const [notSaved, setNotSaved] = useState<string>()

  // The entry is replaced, as the review queue's page is, so browser back leaves the page.
  const turnHistoryPage = (to: number) =>
    setSearchParams(to > 0 ? { page: String(to) } : {}, { replace: true })
  const lastHistoryPage = lastPageOf(changes.data?.total ?? 0, CHANGES_PAGE_SIZE)
  // A page past the end, from an old link, moves to the last.
  const pastTheEnd =
    changes.data !== undefined && !changes.isPlaceholderData && historyPage > lastHistoryPage
  useEffect(() => {
    if (pastTheEnd) turnHistoryPage(lastHistoryPage)
  })

  const modeOptions = MODES.map((mode) => ({ value: mode, label: label(t, MODE_NAMES, mode) }))

  // The control stays enabled while a save runs, so a keyboard user's focus stays on it. A press
  // meanwhile is ignored, so two answers never race for the sentence under the table.
  const commit = (
    send: (settled: { onSuccess: () => void; onError: (error: Error) => void }) => void,
    saved: string,
    failed: (reason: string) => string,
  ) => {
    if (change.isPending || changeCeiling.isPending) return
    setNotSaved(undefined)
    setAnnouncement('')
    send({
      onSuccess: () => setAnnouncement(saved),
      onError: (error) => setNotSaved(failed(tCommon(fallbackErrorKey(error)))),
    })
  }

  const save = (entry: OrganizationTriageMode, mode: TriageMode) =>
    commit(
      (settled) => change.mutate({ organizationId: entry.organization.id, mode }, settled),
      t('modes.announce', {
        organization: entry.organization.name,
        mode: label(t, MODE_NAMES, mode),
      }),
      (reason) => t('modes.notSaved', { organization: entry.organization.name, reason }),
    )

  const saveCeiling = (mode: TriageMode) =>
    commit(
      (settled) => changeCeiling.mutate(mode, settled),
      t('modes.ceiling.announce', { mode: label(t, MODE_NAMES, mode) }),
      (reason) => t('modes.ceiling.notSaved', { reason }),
    )

  const saving = change.isPending
    ? change.variables.organizationId
    : changeCeiling.isPending
      ? SAVING_CEILING
      : undefined

  const columns: DataTableColumn<Row>[] = [
    { key: 'organization', header: t('modes.columns.organization') },
    { key: 'mode', header: t('modes.columns.mode'), width: MODE_WIDTH },
    { key: 'numbers', header: t('modes.columns.numbers'), width: NUMBERS_WIDTH },
  ]

  const rows: Row[] = (modes.data?.items ?? []).map((entry) => ({
    id: entry.organization.id,
    organization: entry.organization.name,
    mode: (
      <>
        <ChoiceMenu<TriageMode>
          label={t('modes.toggle', { organization: entry.organization.name })}
          options={modeOptions}
          value={entry.mode}
          busy={saving === entry.organization.id}
          onChange={(mode) => save(entry, mode)}
        />
        {/* Always a line, so a ceiling that lowers the mode moves no row; it says it in words. */}
        <Text fontSize="14px" color={entry.applying === entry.mode ? 'fg.muted' : 'fg'} mt="4px">
          {t(entry.applying === entry.mode ? 'modes.applies' : 'modes.appliesCapped', {
            mode: label(t, MODE_NAMES, entry.applying),
          })}
        </Text>
      </>
    ),
    numbers: <ModeNumbers organizationId={entry.organization.id} numbers={numbers} />,
  }))

  let table
  if (modes.isPending) {
    table = (
      <Text role="status" color="fg.muted" textAlign="center" py="36px">
        {tCommon('loading')}
      </Text>
    )
  } else if (modes.isLoadingError) {
    table = (
      <Box px={{ base: '16px', sm: '20px' }} py="16px">
        <ProblemText
          flush
          error={tCommon(fallbackErrorKey(modes.error))}
          onRetry={() => void modes.refetch()}
          retrying={modes.isFetching}
        />
      </Box>
    )
  } else {
    table = (
      <DataTable
        columns={columns}
        rows={rows}
        getRowKey={(row) => row.id}
        emptyTitle={t('modes.empty.title')}
        emptyHint={t('modes.empty.body')}
        stacked={{
          templateColumns: 'minmax(0, 1fr)',
          templateAreas: '"organization" "mode" "numbers"',
        }}
      />
    )
  }

  return (
    <>
      <PageHeader
        title={t('modes.title')}
        subtitle={t('modes.subtitle')}
        actions={
          <Button asChild variant="outline" size="sm">
            <RouterLink to="/review-queue">{t('page.title')}</RouterLink>
          </Button>
        }
      />
      <WindowPanel
        as="section"
        aria-labelledby={CEILING_ID}
        nameId={CEILING_ID}
        name={t('modes.ceiling.title')}
      >
        <Flex
          wrap="wrap"
          align="center"
          columnGap="20px"
          rowGap="12px"
          px={{ base: '16px', sm: '20px' }}
          py="16px"
        >
          {/* Every sentence takes the same cell and only the current one shows, so the window is as
              tall as the longest and a change of the ceiling moves nothing below it. */}
          <Box display="grid" flex="1 1 280px" minW="0">
            {MODES.map((mode) => (
              <Text
                key={mode}
                gridArea="1 / 1"
                visibility={modes.data?.ceiling === mode ? 'visible' : 'hidden'}
              >
                {t(`modes.ceiling.hint.${mode}`)}
              </Text>
            ))}
          </Box>
          <Box flex="0 1 240px" minW="0" w="full" maxW="240px">
            {modes.data !== undefined && (
              <ChoiceMenu<TriageMode>
                label={t('modes.ceiling.label')}
                options={modeOptions}
                value={modes.data.ceiling}
                busy={saving === SAVING_CEILING}
                onChange={saveCeiling}
              />
            )}
          </Box>
        </Flex>
      </WindowPanel>
      <WindowPanel
        as="section"
        aria-labelledby={ORGANIZATIONS_ID}
        nameId={ORGANIZATIONS_ID}
        name={t('modes.organizations')}
        meta={modes.data && t('modes.count', { count: modes.data.items.length })}
      >
        <Box
          as="dl"
          m="0"
          px={{ base: '16px', sm: '20px' }}
          py="12px"
          bg="bg.subtle"
          borderBottomWidth="ink"
          borderColor="border.control"
        >
          {MODES.map((mode) => (
            <Flex key={mode} wrap="wrap" columnGap="12px" py="2px">
              <chakra.dt
                flex="0 0 110px"
                fontFamily="mono"
                fontSize="12px"
                fontWeight="600"
                letterSpacing="0.04em"
                textTransform="uppercase"
              >
                {t(MODE_KEYS[mode].name)}
              </chakra.dt>
              <chakra.dd m="0" flex="1 1 240px" minW="0" color="fg.muted">
                {t(MODE_KEYS[mode].hint)}
              </chakra.dd>
            </Flex>
          ))}
        </Box>
        {table}
        {/* A reserved line, so a saved mode moves nothing; the region says the result to a screen reader. */}
        <Box
          px={{ base: '16px', sm: '20px' }}
          py="12px"
          borderTopWidth="1px"
          borderTopStyle="dashed"
          borderColor="border"
        >
          <Text role="status" minH="24px" aria-busy={saving !== undefined}>
            {saving === undefined ? announcement : t('modes.saving')}
          </Text>
          {notSaved !== undefined && <ProblemText flush error={notSaved} />}
        </Box>
      </WindowPanel>
      <WindowPanel
        as="section"
        aria-labelledby={HISTORY_ID}
        nameId={HISTORY_ID}
        name={t('modes.history.title')}
        meta={changes.data && t('modes.history.count', { count: changes.data.total })}
      >
        {changes.isPending ? (
          <Text role="status" color="fg.muted" textAlign="center" py="36px">
            {tCommon('loading')}
          </Text>
        ) : changes.isLoadingError ? (
          <Box px={{ base: '16px', sm: '20px' }} py="16px">
            <ProblemText
              flush
              error={tCommon(fallbackErrorKey(changes.error))}
              onRetry={() => void changes.refetch()}
              retrying={changes.isFetching}
            />
          </Box>
        ) : changes.data.items.length === 0 ? (
          <EmptyState title={t('modes.history.empty.title')}>
            {t('modes.history.empty.body')}
          </EmptyState>
        ) : (
          <Box
            as="ul"
            m="0"
            p="0"
            listStyleType="none"
            aria-busy={changes.isPlaceholderData}
            opacity={changes.isPlaceholderData ? 0.55 : 1}
          >
            {changes.data.items.map((entry) => (
              <Box
                as="li"
                key={`${entry.organization?.id ?? ''}-${entry.changedAt}-${entry.after}`}
                px={{ base: '16px', sm: '20px' }}
                py="12px"
                borderBottomWidth="1px"
                borderBottomStyle="dashed"
                borderColor="border"
                css={{ '&:last-of-type': { borderBottomWidth: '0' } }}
              >
                <Text fontWeight="semibold" overflowWrap="anywhere">
                  {t(entry.organization ? 'modes.history.entry' : 'modes.history.ceilingEntry', {
                    organization: entry.organization?.name,
                    before: label(t, MODE_NAMES, entry.before),
                    after: label(t, MODE_NAMES, entry.after),
                  })}
                </Text>
                <Flex wrap="wrap" columnGap="16px" rowGap="2px" color="fg.muted" fontSize="14px">
                  <span>{t('modes.history.by', { name: entry.changedBy.name })}</span>
                  <chakra.time
                    dateTime={entry.changedAt}
                    title={formatDateTime(activeLanguage(), entry.changedAt)}
                  >
                    {formatDateTime(activeLanguage(), entry.changedAt)}
                  </chakra.time>
                </Flex>
              </Box>
            ))}
          </Box>
        )}
        {changes.data !== undefined && changes.data.total > CHANGES_PAGE_SIZE && (
          <Pager
            page={historyPage}
            total={changes.data.total}
            size={CHANGES_PAGE_SIZE}
            onPage={turnHistoryPage}
          />
        )}
      </WindowPanel>
    </>
  )
}
