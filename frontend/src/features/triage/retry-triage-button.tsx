import { Button } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { useSession } from '../auth/use-auth.ts'
import { problemMessage } from './triage-problems.ts'
import { useTriageAction } from './use-triage-action.ts'

/**
 * Retry of a failed triage, which returns to pending analysis. Named for its ticket, since the
 * failed list holds many. A refusal is handed to `onProblem`, as the decisions' are, because the
 * triage is read again and the button may be gone by then.
 */
export function RetryTriageButton(props: {
  reference: string
  onRetried: () => void
  onProblem: (message: string | undefined) => void
}) {
  const { t } = useTranslation('triage')
  const userId = useSession().data?.id ?? ''
  const retry = useTriageAction(userId, props.reference)
  return (
    <Button
      type="button"
      size="xs"
      variant="outline"
      disabled={retry.isPending || retry.isSuccess}
      aria-label={t('retry.for', { reference: props.reference })}
      onClick={() => {
        props.onProblem(undefined)
        retry.mutate(
          { kind: 'retry' },
          {
            onSuccess: props.onRetried,
            onError: (error) => props.onProblem(problemMessage(t, props.reference, error)),
          },
        )
      }}
    >
      {t('retry.label')}
    </Button>
  )
}
