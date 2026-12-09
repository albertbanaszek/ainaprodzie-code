import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client.ts'
import type { components, paths } from '../../api/types.gen.ts'
import { refreshSummaries, ticketKeys } from '../tickets/use-tickets.ts'

export type TicketTriage = components['schemas']['TicketTriage']
export type TriageProposal = components['schemas']['TriageProposal']
export type PersonsValues = components['schemas']['PersonsValues']
export type TriageState = NonNullable<TicketTriage['state']>
export type ReviewReason = TriageProposal['reviewReasons'][number]
export type TriageOutcome = NonNullable<TicketTriage['outcome']>
export type TriageDecision = NonNullable<TriageProposal['decision']>
export type Reviewer = components['schemas']['NamedRef']

const TRIAGE_PATH = '/api/tickets/{reference}/triage' satisfies keyof paths

/** How often a triage that is not done yet is asked for again. */
const POLL_MS = 2000

/** Whether the analysis is still to run or running, so the answer will change without anyone touching the ticket. */
export function isRunning(state: TriageState | null | undefined): boolean {
  return state === 'PENDING_ANALYSIS' || state === 'ANALYZING'
}

// Under the ticket's key, so every ticket write that refreshes the ticket refreshes its
// triage too (a person's change to a field overrides the proposal). By the session user,
// as the knowledge base's reads are: only support staff may read a triage.
export const triageKey = (reference: string, userId: string) =>
  [...ticketKeys.detail(reference), 'triage', userId] as const

/**
 * A ticket's triage state and latest proposal, asked for again every couple of seconds
 * while the analysis is pending or running. When an analysis that ran under the reader
 * ends in a proposal applied automatically, the ticket is read again: its fields and
 * its history have changed. A customer is refused the triage, so `enabled` is support
 * staff's alone and nothing is sent otherwise.
 */
export function useTriage(userId: string, reference: string, enabled: boolean) {
  const queryClient = useQueryClient()
  const queryKey = triageKey(reference, userId)
  return useQuery({
    queryKey,
    enabled,
    queryFn: async () => {
      const before = queryClient.getQueryData<TicketTriage>(queryKey)
      const triage = await api<TicketTriage>(
        TRIAGE_PATH.replace('{reference}', encodeURIComponent(reference)),
      )
      if (isRunning(before?.state) && triage.outcome === 'APPLIED_AUTOMATICALLY') {
        // The ticket alone, not what sits under its key, which is this very read.
        void queryClient.invalidateQueries({ queryKey: ticketKeys.detail(reference), exact: true })
        refreshSummaries(queryClient)
      }
      return triage
    },
    refetchInterval: (query) => (isRunning(query.state.data?.state) ? POLL_MS : false),
  })
}
