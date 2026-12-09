import { Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { useSession } from '../auth/use-auth.ts'
import type { Reviewer } from './use-triage.ts'

/** Who took the proposal for review, or that nobody has: the one place it is worded, for the queue and the ticket page. */
export function ReviewerLine(props: { reviewer: Reviewer | null }) {
  const { t } = useTranslation('triage')
  const userId = useSession().data?.id
  const { reviewer } = props
  if (reviewer === null) {
    return (
      <Text fontSize="14px" color="fg.muted">
        {t('reviewer.nobody')}
      </Text>
    )
  }
  return (
    <Text fontSize="14px" overflowWrap="anywhere">
      {reviewer.id === userId ? t('reviewer.you') : t('reviewer.name', { name: reviewer.name })}
    </Text>
  )
}
