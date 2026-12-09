import { useMutation, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client.ts'
import type { components, paths } from '../../api/types.gen.ts'
import { refreshTicket } from '../tickets/use-tickets.ts'
import { triageKeys } from './use-review-queue.ts'
import { triageKey, type TicketTriage } from './use-triage.ts'

type CorrectProposalRequest = components['schemas']['CorrectProposalRequest']
type DismissProposalRequest = components['schemas']['DismissProposalRequest']

const TAKE_PATH = '/api/tickets/{reference}/triage/take' satisfies keyof paths
const APPROVE_PATH = '/api/tickets/{reference}/triage/approve' satisfies keyof paths
const CORRECT_PATH = '/api/tickets/{reference}/triage/correct' satisfies keyof paths
const DISMISS_PATH = '/api/tickets/{reference}/triage/dismiss' satisfies keyof paths
const RETRY_PATH = '/api/tickets/{reference}/triage/retry' satisfies keyof paths

/** What a person does to a ticket's triage. Each decision names the proposal the reviewer read. */
export type TriageAction =
  | { kind: 'take' }
  | { kind: 'approve'; proposalId: string }
  | { kind: 'correct'; request: CorrectProposalRequest }
  | { kind: 'dismiss'; request: DismissProposalRequest }
  | { kind: 'retry' }

function send(reference: string, action: TriageAction) {
  const path = (template: string) => template.replace('{reference}', encodeURIComponent(reference))
  switch (action.kind) {
    case 'take':
      return api<TicketTriage>(path(TAKE_PATH), { method: 'POST' })
    case 'approve':
      return api<TicketTriage>(path(APPROVE_PATH), {
        method: 'POST',
        body: {
          proposalId: action.proposalId,
        } satisfies components['schemas']['ApproveProposalRequest'],
      })
    case 'correct':
      return api<TicketTriage>(path(CORRECT_PATH), { method: 'POST', body: action.request })
    case 'dismiss':
      return api<TicketTriage>(path(DISMISS_PATH), { method: 'POST', body: action.request })
    case 'retry':
      return api<TicketTriage>(path(RETRY_PATH), { method: 'POST' })
  }
}

/**
 * Takes, decides or retries one ticket's triage. The answer becomes the ticket page's triage at
 * once. Whatever the outcome, even a refusal, the queue, the failed triages and the counts are
 * read again, and so is the ticket: a decision applies values to it and adds to its history, and
 * a refusal means someone else moved the triage on.
 */
export function useTriageAction(userId: string, reference: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (action: TriageAction) => send(reference, action),
    onSuccess: (triage) => queryClient.setQueryData(triageKey(reference, userId), triage),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: triageKeys.all })
      refreshTicket(queryClient, reference)
    },
  })
}
