import { Box, Button, chakra, Flex } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { activeLanguage } from '../../i18n/index.ts'
import { SourceLink } from '../knowledge/source-link.tsx'
import { formatDateTime, formatDuration } from '../tickets/ticket-labels.ts'
import { entryToggleId } from './review-queue-ids.ts'
import { ReviewerLine } from './reviewer-line.tsx'
import { TriageDecisions, type Decision } from './triage-decisions.tsx'
import { TriageProposalView } from './triage-proposal.tsx'
import type { ReviewQueueEntry } from './use-review-queue.ts'

/**
 * A proposal awaiting review as one row of the queue: the ticket, the time awaiting review and
 * the reviewer, then the ledger and the review reasons, which show what would change and why a
 * person must look. Review unfolds the rest under the row (rationale, sources, the model call)
 * with the decisions at its end, so opening it moves nothing above.
 */
export function ReviewQueueEntryItem(props: {
  entry: ReviewQueueEntry
  open: boolean
  onToggle: () => void
  now: number
  onDecided: (decision: Decision) => void
  onProblem: (message: string | undefined) => void
}) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const { entry, open } = props
  const { ticket, proposal } = entry
  const seconds = Math.max(0, (props.now - Date.parse(proposal.createdAt)) / 1000)
  return (
    <Box
      as="li"
      data-reference={ticket.reference}
      data-open={open}
      px={{ base: '16px', sm: '20px' }}
      py="16px"
      borderBottomWidth="1px"
      borderBottomStyle="dashed"
      borderColor="border"
      css={{ '&:last-of-type': { borderBottomWidth: '0' } }}
    >
      <Flex align="flex-start" gap="12px" wrap="wrap">
        <Box flex="1 1 240px" minW="0" overflowWrap="anywhere">
          <SourceLink
            fontSize="15px"
            fontWeight="semibold"
            source={{
              kind: 'TICKET',
              sourceId: ticket.reference,
              title: ticket.title,
              headings: [],
            }}
          />
        </Box>
        <Button
          id={entryToggleId(ticket.reference)}
          type="button"
          size="xs"
          variant="outline"
          flexShrink="0"
          aria-expanded={open}
          aria-label={t(open ? 'entry.hideLabel' : 'entry.reviewLabel', {
            reference: ticket.reference,
          })}
          onClick={props.onToggle}
        >
          {t(open ? 'entry.hide' : 'entry.review')}
        </Button>
      </Flex>
      <Flex wrap="wrap" columnGap="16px" rowGap="2px" mt="4px">
        <chakra.time
          fontSize="14px"
          dateTime={proposal.createdAt}
          title={formatDateTime(activeLanguage(), proposal.createdAt)}
        >
          {seconds < 60
            ? t('entry.awaitingNow')
            : t('entry.awaiting', { duration: formatDuration(tCommon, seconds) })}
        </chakra.time>
        <ReviewerLine reviewer={entry.reviewer} />
      </Flex>
      <Box mt="12px">
        <TriageProposalView proposal={proposal} current={ticket} brief={!open} />
      </Box>
      {open && (
        <Box mt="16px">
          <TriageDecisions
            key={proposal.id}
            reference={ticket.reference}
            proposal={proposal}
            reviewer={entry.reviewer}
            onDecided={props.onDecided}
            onProblem={props.onProblem}
          />
        </Box>
      )}
    </Box>
  )
}
