import type { TFunction } from 'i18next'
import { fallbackErrorKey, ProblemError } from '../../api/errors.ts'

// Problem slugs are open strings in the contract, so this map cannot be exhaustive: a slug it
// does not name reads as the generic error.
const PROBLEM_KEYS: Record<string, string | undefined> = {
  'triage/not-awaiting-review': 'problems.notAwaitingReview',
  'triage/overridden': 'problems.overridden',
  'triage/needs-analysis-again': 'problems.needsAnalysisAgain',
  'triage/not-failed': 'problems.notFailed',
  'ticket/not-found': 'problems.ticketNotFound',
}

const FIELD_CODE_KEYS: Record<string, string | undefined> = {
  'field.required': 'common:errors.field.required',
  'field.too-long': 'common:errors.field.too-long',
  'category.unknown': 'problems.unknownValue',
  'priority.unknown': 'problems.unknownValue',
  'teamId.unknown': 'problems.unknownValue',
}

/** The code of the first validation error on `field`, if the refusal names one. */
export function fieldCode(error: Error, field: string): string | undefined {
  if (!(error instanceof ProblemError) || error.status !== 422) return undefined
  return error.fieldErrors.find((fieldError) => fieldError.field === field)?.code
}

/** What is wrong with one field, from its `errors[].code`. */
export function fieldMessage(t: TFunction, code: string): string {
  return t(FIELD_CODE_KEYS[code] ?? 'common:errors.generic')
}

/**
 * Why a triage action was refused, in the domain's words and led by the ticket it was
 * about, since the sentence is shown where the ticket's own controls may be gone.
 */
export function problemMessage(t: TFunction, reference: string, error: Error): string {
  const key = error instanceof ProblemError ? PROBLEM_KEYS[error.slug] : undefined
  return t('problems.about', {
    reference,
    message: t(key ?? `common:${fallbackErrorKey(error)}`),
  })
}
