import { Box, Stack, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { Chip } from '../../components/ui/chip.tsx'
import { REVIEW_REASON_KEYS } from './triage-labels.ts'
import type { ReviewReason } from './use-triage.ts'
import type { TriageMode } from './use-triage-modes.ts'

/**
 * Why a triage proposal waits for a person: each review reason as a stamp over the
 * sentence that says what it asks of the reviewer, or, `brief`, as stamps alone in a wrapping
 * row, for a queue entry that is not open. A proposal with none is clear-cut, and says so, unless
 * it was made in review mode, which holds every proposal for a person: then it says why it waits
 * (triage ADR 0009). The one place review reasons are worded, for every view of a proposal.
 */
export function ReviewReasons(props: {
  reasons: ReviewReason[]
  mode: TriageMode
  brief?: boolean
}) {
  const { t } = useTranslation('triage')
  if (props.reasons.length === 0) {
    return (
      <Text color="fg.muted">
        {t(props.mode === 'REVIEW' ? 'reviewReason.noneInReview' : 'reviewReason.none')}
      </Text>
    )
  }
  return (
    <Stack
      as="ul"
      aria-label={props.brief ? t('reviewReasons') : undefined}
      direction={props.brief ? 'row' : 'column'}
      wrap="wrap"
      gap={props.brief ? '6px' : '12px'}
      listStyleType="none"
      m="0"
      p="0"
    >
      {props.reasons.map((reason) => {
        // A reason newer than this bundle shows its raw code and no sentence, not a wrong one.
        const keys = (
          REVIEW_REASON_KEYS as Record<
            string,
            (typeof REVIEW_REASON_KEYS)[ReviewReason] | undefined
          >
        )[reason]
        return (
          <Box as="li" key={reason} data-review-reason={reason}>
            <Chip>{keys ? t(keys.name) : reason}</Chip>
            {keys && !props.brief && (
              <Text mt="4px" fontSize="14px" color="fg.muted">
                {t(keys.hint)}
              </Text>
            )}
          </Box>
        )
      })}
    </Stack>
  )
}
