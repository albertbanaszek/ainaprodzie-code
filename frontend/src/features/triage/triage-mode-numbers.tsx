import type { ReactNode } from 'react'
import { Box, chakra, Flex, Text } from '@chakra-ui/react'
import type { UseQueryResult } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { activeLanguage } from '../../i18n/index.ts'
import { MODE_KEYS } from './triage-labels.ts'
import type { PromptVersionNumbers, TriageNumbers } from './use-triage-numbers.ts'

const percent = (share: number) =>
  new Intl.NumberFormat(activeLanguage(), { style: 'percent', maximumFractionDigits: 0 }).format(
    share,
  )

/**
 * What the proposals of one organization did, as the cell of its row: one block per prompt version,
 * the newest first, each with the shadow proposals' agreement with what a person decided, the
 * proposals decided in review mode and those applied in automatic mode. A proposal counts under the
 * mode it was made in, so these numbers do not move when the mode does. An organization with none
 * says so in words: a row of zeros would read as a result.
 */
export function ModeNumbers(props: {
  organizationId: string
  numbers: UseQueryResult<TriageNumbers>
}) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const { numbers } = props

  if (numbers.isPending) {
    return <Text color="fg.muted">{tCommon('loading')}</Text>
  }
  if (numbers.isLoadingError) {
    return <Text color="fg.muted">{t('modes.numbers.unavailable')}</Text>
  }
  const versions =
    numbers.data.items.find((entry) => entry.organization.id === props.organizationId)?.versions ??
    []
  if (versions.length === 0) {
    return <Text color="fg.muted">{t('modes.numbers.none')}</Text>
  }
  return (
    <Box as="ul" m="0" p="0" listStyleType="none" display="grid" rowGap="12px">
      {versions.map((version) => (
        <Box as="li" key={version.promptVersion} minW="0">
          <Text
            fontFamily="mono"
            fontSize="11px"
            fontWeight="600"
            letterSpacing="0.07em"
            color="fg.muted"
            overflowWrap="anywhere"
          >
            {t('modes.numbers.prompt', { version: version.promptVersion })}
          </Text>
          <VersionNumbers version={version} />
        </Box>
      ))}
    </Box>
  )
}

function VersionNumbers(props: { version: PromptVersionNumbers }) {
  const { t } = useTranslation('triage')
  const { review, automatic, shadow } = props.version
  const decided = review.approved + review.corrected + review.dismissed
  const applied = automatic.applied + automatic.overridden

  return (
    <Box as="dl" m="0" display="grid" rowGap="4px">
      <Group name={t(MODE_KEYS.SHADOW.name)}>
        {shadow.proposals === 0 ? (
          <Text color="fg.muted">{t('modes.numbers.shadow.none')}</Text>
        ) : (
          <>
            <Text>
              {t('modes.numbers.shadow.counts', {
                proposals: shadow.proposals,
                compared: shadow.compared,
                notComparedYet: shadow.notComparedYet,
              })}
            </Text>
            {shadow.categoryAgreement === null ||
            shadow.priorityAgreement === null ||
            shadow.teamAgreement === null ? (
              <Text color="fg.muted">{t('modes.numbers.shadow.agreementNone')}</Text>
            ) : (
              <>
                <Text color="fg.muted">
                  {t('modes.numbers.shadow.agreement', {
                    category: percent(shadow.categoryAgreement),
                    priority: percent(shadow.priorityAgreement),
                    team: percent(shadow.teamAgreement),
                  })}
                </Text>
                <Text color="fg.muted">
                  {t('modes.numbers.shadow.offByOne', {
                    offByOne: shadow.priorityOffByOneStep,
                    compared: shadow.compared,
                  })}
                </Text>
              </>
            )}
            <Text color="fg.muted">
              {t('modes.numbers.shadow.withReviewReason', {
                reasons: shadow.withReviewReason,
                proposals: shadow.proposals,
              })}
            </Text>
          </>
        )}
      </Group>
      <Group name={t(MODE_KEYS.REVIEW.name)}>
        {decided === 0 ? (
          <Text color="fg.muted">{t('modes.numbers.review.none')}</Text>
        ) : (
          <>
            <Text>
              {t('modes.numbers.review.outcomes', {
                approved: review.approved,
                corrected: review.corrected,
                dismissed: review.dismissed,
              })}
            </Text>
            <Text color="fg.muted">
              {review.correctionShare === null
                ? t('modes.numbers.review.shareNone')
                : t('modes.numbers.review.share', { share: percent(review.correctionShare) })}
            </Text>
            {review.decidedWithoutReviewReason > 0 && (
              <Text color="fg.muted">
                {t('modes.numbers.review.withoutReason', {
                  approved: review.approvedWithoutReviewReason,
                  decided: review.decidedWithoutReviewReason,
                })}
              </Text>
            )}
          </>
        )}
      </Group>
      <Group name={t(MODE_KEYS.AUTOMATIC.name)}>
        {applied === 0 ? (
          <Text color="fg.muted">{t('modes.numbers.automatic.none')}</Text>
        ) : (
          <Text>
            {t('modes.numbers.automatic.counts', {
              applied: automatic.applied,
              overridden: automatic.overridden,
            })}
          </Text>
        )}
      </Group>
    </Box>
  )
}

/** One mode's numbers: its name in mono capitals, then what they say. */
function Group(props: { name: string; children: ReactNode }) {
  return (
    <Flex wrap="wrap" columnGap="12px" rowGap="0">
      <chakra.dt
        flex="0 0 96px"
        fontFamily="mono"
        fontSize="11px"
        fontWeight="600"
        letterSpacing="0.07em"
        textTransform="uppercase"
        color="fg.muted"
        pt="3px"
      >
        {props.name}
      </chakra.dt>
      <chakra.dd m="0" flex="1 1 200px" minW="0">
        {props.children}
      </chakra.dd>
    </Flex>
  )
}
