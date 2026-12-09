import { Box, chakra, Flex, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { activeLanguage } from '../../i18n/index.ts'
import { SourceLink } from '../knowledge/source-link.tsx'
import { formatDateTime } from '../tickets/ticket-labels.ts'
import { failedEntryId } from './review-queue-ids.ts'
import { RetryTriageButton } from './retry-triage-button.tsx'
import type { FailedTriage } from './use-review-queue.ts'

/** A failed triage as one row of the failed list: the ticket, when and why it failed, and Retry. */
export function FailedTriageEntry(props: {
  entry: FailedTriage
  onRetried: () => void
  onProblem: (message: string | undefined) => void
}) {
  const { t } = useTranslation('triage')
  const { ticket, failedAt, failureReason } = props.entry
  return (
    <Box
      as="li"
      id={failedEntryId(ticket.reference)}
      tabIndex={-1}
      data-reference={ticket.reference}
      px={{ base: '16px', sm: '20px' }}
      py="16px"
      borderBottomWidth="1px"
      borderBottomStyle="dashed"
      borderColor="border"
      css={{ '&:last-of-type': { borderBottomWidth: '0' } }}
      _focus={{ outline: 'none' }}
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
        <RetryTriageButton
          reference={ticket.reference}
          onRetried={props.onRetried}
          onProblem={props.onProblem}
        />
      </Flex>
      <chakra.time display="block" mt="4px" fontSize="14px" color="fg.muted" dateTime={failedAt}>
        {t('failed.at', { time: formatDateTime(activeLanguage(), failedAt) })}
      </chakra.time>
      {/* The server's sentence is English whatever the page's language; the fallback is the page's. */}
      <Text
        mt="8px"
        fontSize="14px"
        overflowWrap="anywhere"
        lang={failureReason ? 'en' : undefined}
      >
        {failureReason ?? t('failedUnknown')}
      </Text>
    </Box>
  )
}
