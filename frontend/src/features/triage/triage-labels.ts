import type { ReviewReason, TriageState } from './use-triage.ts'
import type { TriageMode } from './use-triage-modes.ts'

/** The name of each triage mode and the sentence that says what it does to a proposal. */
export const MODE_KEYS: Record<TriageMode, { name: string; hint: string }> = {
  STOPPED: { name: 'modes.mode.STOPPED.name', hint: 'modes.mode.STOPPED.hint' },
  SHADOW: { name: 'modes.mode.SHADOW.name', hint: 'modes.mode.SHADOW.hint' },
  REVIEW: { name: 'modes.mode.REVIEW.name', hint: 'modes.mode.REVIEW.hint' },
  AUTOMATIC: { name: 'modes.mode.AUTOMATIC.name', hint: 'modes.mode.AUTOMATIC.hint' },
}

export const STATE_KEYS: Record<TriageState, string> = {
  PENDING_ANALYSIS: 'state.PENDING_ANALYSIS',
  ANALYZING: 'state.ANALYZING',
  AWAITING_REVIEW: 'state.AWAITING_REVIEW',
  COMPLETED: 'state.COMPLETED',
  FAILED: 'state.FAILED',
}

/** The name of each review reason and the sentence that says what it asks of the reviewer. */
export const REVIEW_REASON_KEYS: Record<ReviewReason, { name: string; hint: string }> = {
  INCOMPLETE_DESCRIPTION: {
    name: 'reviewReason.INCOMPLETE_DESCRIPTION.name',
    hint: 'reviewReason.INCOMPLETE_DESCRIPTION.hint',
  },
  AMBIGUOUS_CATEGORY: {
    name: 'reviewReason.AMBIGUOUS_CATEGORY.name',
    hint: 'reviewReason.AMBIGUOUS_CATEGORY.hint',
  },
  SEVERAL_TEAMS_FIT: {
    name: 'reviewReason.SEVERAL_TEAMS_FIT.name',
    hint: 'reviewReason.SEVERAL_TEAMS_FIT.hint',
  },
  SUSPECTED_INJECTION: {
    name: 'reviewReason.SUSPECTED_INJECTION.name',
    hint: 'reviewReason.SUSPECTED_INJECTION.hint',
  },
  CRITICAL_PRIORITY: {
    name: 'reviewReason.CRITICAL_PRIORITY.name',
    hint: 'reviewReason.CRITICAL_PRIORITY.hint',
  },
  NO_CLOSE_MATCH: {
    name: 'reviewReason.NO_CLOSE_MATCH.name',
    hint: 'reviewReason.NO_CLOSE_MATCH.hint',
  },
  ASSIGNED_IN_OTHER_TEAM: {
    name: 'reviewReason.ASSIGNED_IN_OTHER_TEAM.name',
    hint: 'reviewReason.ASSIGNED_IN_OTHER_TEAM.hint',
  },
}
