import { useRef, useState } from 'react'
import { Box, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { fallbackErrorKey } from '../../api/errors.ts'
import { Chip } from '../../components/ui/chip.tsx'
import { Panel, PanelHead } from '../../components/ui/panel.tsx'
import { ProblemText } from '../../components/ui/problem-text.tsx'
import { useSession } from '../auth/use-auth.ts'
import { label } from '../tickets/ticket-labels.ts'
import { RetryTriageButton } from './retry-triage-button.tsx'
import { ReviewerLine } from './reviewer-line.tsx'
import { STATE_KEYS } from './triage-labels.ts'
import { TriageDecisions } from './triage-decisions.tsx'
import { TriageOutcomeView } from './triage-outcome.tsx'
import { TriageProposalView, type TicketValues } from './triage-proposal.tsx'
import { isRunning, useTriage } from './use-triage.ts'

const HEADING_ID = 'ticket-triage-heading'

/**
 * Where the ticket's triage stands and what it proposes, for support staff reading
 * the ticket: the triage state, the failure when the analysis failed (with Retry) or was
 * delayed, the latest triage proposal beside the ticket's own values, and who is reviewing
 * it with the decisions while it awaits review, or how it ended once completed. A
 * customer is not asked for it and sees nothing, and neither does a ticket raised
 * before triage existed. The one place the ticket page knows about triage; it
 * asks for the ticket's values rather than being told whether to show.
 *
 * Once a decision or a retry is taken the controls go and the focus moves to the state, which
 * says what became of the triage. A refusal is told under the state, which outlasts the
 * controls it refused.
 */
export function TriagePanel(props: { reference: string; current: TicketValues }) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const session = useSession().data
  const isSupport = session?.roles.includes('SUPPORT') === true
  const triage = useTriage(session?.id ?? '', props.reference, isSupport)
  const [problem, setProblem] = useState<string>()
  const status = useRef<HTMLDivElement>(null)
  const settled = () => status.current?.focus()

  if (!isSupport || triage.isPending) return null
  // Only a triage that never loaded gives way to the failure. A failed refetch
  // keeps the loaded panel, as the ticket page keeps a loaded ticket.
  if (triage.isLoadingError) {
    return (
      <Panel as="section" aria-labelledby={HEADING_ID}>
        <PanelHead id={HEADING_ID} title={t('title')} />
        <ProblemText
          flush
          error={tCommon(fallbackErrorKey(triage.error))}
          onRetry={() => void triage.refetch()}
          retrying={triage.isFetching}
        />
      </Panel>
    )
  }
  const { state, failureReason, proposal, outcome, reviewer, personsValues } = triage.data
  // A ticket raised before triage existed has no triage.
  if (!state) return null

  return (
    <Panel as="section" aria-labelledby={HEADING_ID}>
      <PanelHead id={HEADING_ID} title={t('title')} />
      {/* Polite, so the state changing under the reader (analysis done) is read once. */}
      <Box
        ref={status}
        role="status"
        data-state={state}
        tabIndex={-1}
        // Focused by the app once a decision is taken, not reached by Tab: a status is no control, so no ring.
        _focus={{ outline: 'none' }}
        mb={proposal || failureReason ? '14px' : undefined}
      >
        <Chip>{label(t, STATE_KEYS, state)}</Chip>
        {isRunning(state) && (
          <Text mt="6px" fontSize="14px" color="fg.muted">
            {t('running')}
          </Text>
        )}
        {state === 'AWAITING_REVIEW' && (
          <Box mt="8px">
            <ReviewerLine reviewer={reviewer} />
          </Box>
        )}
        {state === 'COMPLETED' && outcome && (
          <TriageOutcomeView outcome={outcome} proposal={proposal} />
        )}
      </Box>
      {problem !== undefined && (
        <Box mb="14px">
          <ProblemText flush error={problem} />
        </Box>
      )}
      {state === 'FAILED' && (
        <>
          {/* The server's sentence is English whatever the page's language; the fallback is the page's. */}
          <ProblemText
            flush
            lang={failureReason ? 'en' : undefined}
            error={failureReason ?? t('failedUnknown')}
          />
          <Box mt="10px">
            <RetryTriageButton
              reference={props.reference}
              onRetried={settled}
              onProblem={setProblem}
            />
          </Box>
        </>
      )}
      {state === 'PENDING_ANALYSIS' && failureReason && (
        <Box bg="bg.muted" borderRadius="control" px="12px" py="10px" fontSize="14px">
          <Text fontWeight="semibold">{t('delayed')}</Text>
          {/* The server's sentence, in English whatever the page's language. */}
          <Text lang="en" overflowWrap="anywhere">
            {failureReason}
          </Text>
        </Box>
      )}
      {proposal && (
        <TriageProposalView
          proposal={proposal}
          current={props.current}
          decided={personsValues ?? undefined}
        />
      )}
      {state === 'AWAITING_REVIEW' && proposal && (
        <Box mt="18px">
          <TriageDecisions
            key={proposal.id}
            reference={props.reference}
            proposal={proposal}
            reviewer={reviewer}
            onDecided={settled}
            onProblem={setProblem}
          />
        </Box>
      )}
    </Panel>
  )
}
