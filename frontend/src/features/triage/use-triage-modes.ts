import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client.ts'
import type { components, paths } from '../../api/types.gen.ts'
import { triageKeys } from './use-review-queue.ts'

export type OrganizationModes = components['schemas']['OrganizationModes']
export type OrganizationTriageMode = OrganizationModes['items'][number]
export type TriageMode = OrganizationTriageMode['mode']
export type TriageModeChanges = components['schemas']['TriageModeChanges']
export type TriageModeChange = TriageModeChanges['items'][number]

const MODES_PATH = '/api/triage/modes' satisfies keyof paths
const CEILING_PATH = '/api/triage/ceiling' satisfies keyof paths
const MODE_PATH = '/api/triage/modes/{organizationId}' satisfies keyof paths
const MODE_CHANGES_PATH = '/api/triage/mode-changes' satisfies keyof paths

export const CHANGES_PAGE_SIZE = 10

// Under the triage keys, so a decision's refresh reads the modes too, and by the session user as the queue's reads are.
export const modeKeys = {
  all: (userId: string) => [...triageKeys.all, userId, 'modes'] as const,
  changes: (userId: string, page: number) => [...modeKeys.all(userId), 'changes', page] as const,
}

/** The ceiling over every organization's mode and every organization with the mode it is in, by name. */
export function useTriageModes(userId: string) {
  return useQuery({
    queryKey: [...modeKeys.all(userId), 'list'],
    queryFn: () => api<OrganizationModes>(MODES_PATH),
  })
}

/** One page of the history of mode changes, the latest first; the page before stays while the next loads. */
export function useModeChanges(userId: string, page: number) {
  return useQuery({
    queryKey: modeKeys.changes(userId, page),
    queryFn: () =>
      api<TriageModeChanges>(`${MODE_CHANGES_PATH}?page=${page}&size=${CHANGES_PAGE_SIZE}`),
    placeholderData: keepPreviousData,
  })
}

/**
 * Sets one organization's mode and nothing else: the last write wins, so what someone else changed
 * since the page loaded stays as they left it. The answer replaces the organization's row at once,
 * and the modes and the history are read again whatever the outcome, since a refusal means they moved.
 */
export function useChangeMode(userId: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (change: { organizationId: string; mode: TriageMode }) =>
      api<OrganizationTriageMode>(
        MODE_PATH.replace('{organizationId}', encodeURIComponent(change.organizationId)),
        {
          method: 'PUT',
          body: { mode: change.mode } satisfies components['schemas']['ChangeModeRequest'],
        },
      ),
    onSuccess: (changed) =>
      queryClient.setQueryData<OrganizationModes>([...modeKeys.all(userId), 'list'], (modes) =>
        modes === undefined
          ? modes
          : {
              ...modes,
              items: modes.items.map((entry) =>
                entry.organization.id === changed.organization.id ? changed : entry,
              ),
            },
      ),
    onSettled: () => queryClient.invalidateQueries({ queryKey: modeKeys.all(userId) }),
  })
}

/**
 * Sets the ceiling over every organization's mode. What applies to each organization depends on it,
 * so the answer is no row's to patch: the modes and the history are read again, whatever the outcome.
 */
export function useChangeCeiling(userId: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (mode: TriageMode) =>
      api<components['schemas']['TriageCeiling']>(CEILING_PATH, {
        method: 'PUT',
        body: { mode } satisfies components['schemas']['ChangeModeRequest'],
      }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: modeKeys.all(userId) }),
  })
}
