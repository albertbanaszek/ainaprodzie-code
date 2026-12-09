import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client.ts'
import type { components, paths } from '../../api/types.gen.ts'
import { triageKeys } from './use-review-queue.ts'

export type TriageNumbers = components['schemas']['TriageNumbers']
export type OrganizationTriageNumbers = TriageNumbers['items'][number]
export type PromptVersionNumbers = OrganizationTriageNumbers['versions'][number]

const NUMBERS_PATH = '/api/triage/numbers' satisfies keyof paths

// Under the triage keys, so a decision's refresh reads the numbers too, and by the session user as the queue's reads are.
export const numbersKey = (userId: string) => [...triageKeys.all, userId, 'numbers'] as const

/**
 * How each organization's proposals are doing, per prompt version, counted under the mode they were
 * made in. The server computes them on every read, so a mode change moves none of them.
 */
export function useTriageNumbers(userId: string) {
  return useQuery({
    queryKey: numbersKey(userId),
    queryFn: () => api<TriageNumbers>(NUMBERS_PATH),
  })
}
