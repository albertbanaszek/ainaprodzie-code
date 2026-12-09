import { ticketSummary } from '../tickets/ticket-fixtures.ts'
import type { TicketValues } from './triage-proposal.tsx'
import type { FailedTriage, ReviewQueueEntry } from './use-review-queue.ts'
import type { TicketTriage, TriageProposal } from './use-triage.ts'
import type { PromptVersionNumbers } from './use-triage-numbers.ts'

/** Test-only payloads shaped by the generated contract types. */
export function triageProposal(overrides: Partial<TriageProposal> = {}): TriageProposal {
  return {
    id: '00000000-0000-0000-0000-0000000f0001',
    category: 'QUESTION',
    priority: 'NORMAL',
    team: { id: '00000000-0000-0000-0000-0000000c0001', name: 'Billing' },
    rationale: 'The customer asks how to change the plan, which the billing article answers.',
    sources: [
      { kind: 'ARTICLE', id: 'billing-and-plans', title: 'Billing, plans and invoices' },
      { kind: 'TICKET', id: 'RET-1024', title: 'Opening the CSV export in Excel' },
    ],
    reviewReasons: ['AMBIGUOUS_CATEGORY', 'NO_CLOSE_MATCH'],
    analyzedCategory: 'BUG',
    analyzedPriority: 'NORMAL',
    analyzedTeam: { id: '00000000-0000-0000-0000-0000000c0002', name: 'Projects' },
    promptVersion: '3f9c2a71b0de',
    modelAlias: 'triage',
    providerModel: 'gemini/gemini-3.5-flash-lite',
    inputTokens: 1204,
    outputTokens: 310,
    costUsd: 0.0042,
    traceId: null,
    createdAt: '2026-10-08T08:01:00Z',
    mode: 'AUTOMATIC',
    decision: null,
    ...overrides,
  }
}

export function ticketTriage(overrides: Partial<TicketTriage> = {}): TicketTriage {
  return {
    state: 'AWAITING_REVIEW',
    outcome: null,
    failureReason: null,
    reviewer: null,
    proposal: triageProposal(),
    shadowProposal: false,
    personsValues: null,
    ...overrides,
  }
}

/** The ticket the proposal is set against: a bug owned by Projects, which the proposal would change. */
export const CURRENT_VALUES: TicketValues = {
  category: 'BUG',
  priority: 'NORMAL',
  team: { id: '00000000-0000-0000-0000-0000000c0002', name: 'Projects' },
}

/** The ticket of a queue entry: the bug owned by Projects that `triageProposal` would make a question for Billing. */
const queuedTicket = (reference: string, title: string) =>
  ticketSummary({ reference, title, ...CURRENT_VALUES })

export function reviewQueueEntry(
  overrides: Partial<ReviewQueueEntry> = {},
  reference = 'RET-1042',
  title = 'Export does not work',
): ReviewQueueEntry {
  return {
    ticket: queuedTicket(reference, title),
    proposal: triageProposal(),
    reviewer: null,
    ...overrides,
  }
}

export function failedTriage(
  overrides: Partial<FailedTriage> = {},
  reference = 'RET-1050',
  title = 'Cannot sign in with Okta',
): FailedTriage {
  return {
    ticket: queuedTicket(reference, title),
    failureReason: 'The model answered twice with a team that does not exist.',
    failedAt: '2026-10-08T08:30:00Z',
    ...overrides,
  }
}

/** What one prompt version's proposals did: three decided in review mode, nothing applied automatically, none kept in shadow. */
export function promptVersionNumbers(
  overrides: Partial<PromptVersionNumbers> = {},
): PromptVersionNumbers {
  return {
    promptVersion: '3f9c2a71b0de',
    review: {
      approved: 2,
      corrected: 1,
      dismissed: 0,
      correctionShare: 1 / 3,
      decidedWithoutReviewReason: 2,
      approvedWithoutReviewReason: 1,
    },
    automatic: { applied: 0, overridden: 0 },
    shadow: {
      proposals: 0,
      compared: 0,
      notComparedYet: 0,
      categoryAgreement: null,
      priorityAgreement: null,
      teamAgreement: null,
      priorityOffByOneStep: 0,
      withReviewReason: 0,
    },
    ...overrides,
  }
}
