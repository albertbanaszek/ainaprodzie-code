import { Stack, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { activeLanguage } from '../../i18n/index.ts'
import {
  CATEGORY_KEYS,
  FIELD_KEYS,
  formatDateTime,
  label,
  PRIORITY_KEYS,
} from '../tickets/ticket-labels.ts'
import type { TriageOutcome, TriageProposal } from './use-triage.ts'

/** What each way a completed triage ended is called, and the sentence that says what became of the ticket. */
const OUTCOME_KEYS: Record<TriageOutcome, { title: string; body: string }> = {
  APPLIED_AUTOMATICALLY: {
    title: 'outcome.APPLIED_AUTOMATICALLY.title',
    body: 'outcome.APPLIED_AUTOMATICALLY.body',
  },
  APPROVED: { title: 'outcome.APPROVED.title', body: 'outcome.APPROVED.body' },
  CORRECTED: { title: 'outcome.CORRECTED.title', body: 'outcome.CORRECTED.body' },
  DISMISSED: { title: 'outcome.DISMISSED.title', body: 'outcome.DISMISSED.body' },
  OVERRIDDEN: { title: 'outcome.OVERRIDDEN.title', body: 'outcome.OVERRIDDEN.body' },
  SHADOW: { title: 'outcome.SHADOW.title', body: 'outcome.SHADOW.body' },
}

/**
 * How a completed triage ended: applied automatically, approved, corrected or dismissed by
 * whom and when, overridden, or kept in shadow, which names no values until the proposal is
 * compared with what a person decided and shown (triage ADR 0010). A correction names the values it applied that differ from the
 * proposed ones; a dismissal gives its reason.
 */
export function TriageOutcomeView(props: {
  outcome: TriageOutcome
  proposal: TriageProposal | null
}) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const language = activeLanguage()
  const { outcome, proposal } = props
  // An outcome newer than this bundle shows its raw code and no sentence, not a wrong one.
  const keys = (OUTCOME_KEYS as Record<string, (typeof OUTCOME_KEYS)[TriageOutcome] | undefined>)[
    outcome
  ]
  const decision = proposal?.decision ?? null
  const applied =
    outcome === 'CORRECTED' && proposal !== null && decision !== null
      ? [
          decision.category !== null &&
            decision.category !== proposal.category && {
              field: label(tCommon, FIELD_KEYS, 'CATEGORY'),
              value: label(tCommon, CATEGORY_KEYS, decision.category),
              proposed: label(tCommon, CATEGORY_KEYS, proposal.category),
            },
          decision.priority !== null &&
            decision.priority !== proposal.priority && {
              field: label(tCommon, FIELD_KEYS, 'PRIORITY'),
              value: label(tCommon, PRIORITY_KEYS, decision.priority),
              proposed: label(tCommon, PRIORITY_KEYS, proposal.priority),
            },
          decision.team !== null &&
            decision.team.id !== proposal.team.id && {
              field: label(tCommon, FIELD_KEYS, 'TEAM'),
              value: decision.team.name,
              proposed: proposal.team.name,
            },
        ].filter((row) => row !== false)
      : []
  return (
    <Stack data-outcome={outcome} gap="4px" mt="10px" fontSize="14px">
      <Text fontWeight="semibold" fontSize="15px">
        {keys ? t(keys.title) : outcome}
      </Text>
      {keys && (
        <Text color="fg.muted">
          {/* A shadow proposal that is shown has been compared with what a person decided. */}
          {t(outcome === 'SHADOW' && proposal ? 'outcome.SHADOW.comparedBody' : keys.body)}
        </Text>
      )}
      {decision !== null && (
        <Text>
          {t('outcome.decidedBy', {
            name: decision.decidedBy.name,
            time: formatDateTime(language, decision.decidedAt),
          })}
        </Text>
      )}
      {applied.map((row) => (
        <Text key={row.field}>{t('outcome.applied', row)}</Text>
      ))}
      {outcome === 'DISMISSED' && decision?.dismissalReason && (
        <Text overflowWrap="anywhere">
          {t('outcome.reason', { reason: decision.dismissalReason })}
        </Text>
      )}
    </Stack>
  )
}
