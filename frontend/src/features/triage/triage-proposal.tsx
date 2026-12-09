import type { ReactNode } from 'react'
import { Box, chakra, Flex, Heading, Stack, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { activeLanguage } from '../../i18n/index.ts'
import { SourceLink } from '../knowledge/source-link.tsx'
import {
  CATEGORY_KEYS,
  formatDateTime,
  FIELD_KEYS,
  label,
  priorityEmphasis,
  PRIORITY_KEYS,
} from '../tickets/ticket-labels.ts'
import type { TicketSummary } from '../tickets/use-tickets.ts'
import { ReviewReasons } from './review-reasons.tsx'
import type { PersonsValues, TriageProposal } from './use-triage.ts'

/** From this much room the ledger's three rows sit side by side; 860px leaves each about 170px for its value. */
const LEDGER_BESIDE = '@container ledger (min-width: 860px)'

/** What the ticket holds now, to set the proposal against. */
export type TicketValues = Pick<TicketSummary, 'category' | 'priority' | 'team'>

/** A small heading over one part of the proposal, in the label voice. */
function PartLabel(props: { children: ReactNode }) {
  return (
    <Heading
      as="h3"
      mb="6px"
      fontFamily="mono"
      fontSize="11px"
      lineHeight="16px"
      fontWeight="600"
      letterSpacing="0.06em"
      textTransform="uppercase"
      color="fg.muted"
    >
      {props.children}
    </Heading>
  )
}

/**
 * One proposed field beside what the ticket holds, or beside what a person decided for a
 * shadow proposal. A field that differs is set on Tone with the proposed value in semibold
 * and the other one named under it; one that agrees says so, quietly. Words carry the
 * difference, the fill only helps the eye find it.
 */
function LedgerRow(props: {
  term: string
  proposed: ReactNode
  proposedStyle?: { color: string; fontWeight: string }
  current: string
  differs: boolean
  decided: boolean
}) {
  const { t } = useTranslation('triage')
  return (
    <Box
      data-differs={props.differs}
      display="grid"
      gridTemplateColumns="84px minmax(0, 1fr)"
      columnGap="12px"
      px="10px"
      py="8px"
      borderRadius="control"
      bg={props.differs ? 'bg.muted' : undefined}
    >
      <chakra.dt
        color="fg.muted"
        fontFamily="mono"
        fontSize="11px"
        lineHeight="20px"
        fontWeight="600"
        letterSpacing="0.06em"
        textTransform="uppercase"
      >
        {props.term}
      </chakra.dt>
      <chakra.dd minW="0" overflowWrap="anywhere">
        <Text
          color={props.differs ? 'fg' : 'fg.muted'}
          fontWeight={props.differs ? 'semibold' : 'normal'}
          {...(props.differs ? undefined : props.proposedStyle)}
        >
          {props.proposed}
        </Text>
        <Text
          fontSize="12px"
          color={props.differs ? 'fg' : 'fg.muted'}
          fontWeight={props.differs ? 'semibold' : 'normal'}
        >
          {props.differs
            ? t(props.decided ? 'ledger.decided' : 'ledger.now', { value: props.current })
            : t(props.decided ? 'ledger.sameAsDecided' : 'ledger.same')}
        </Text>
      </chakra.dd>
    </Box>
  )
}

function ModelFootnote(props: { proposal: TriageProposal }) {
  const { t } = useTranslation('triage')
  const language = activeLanguage()
  const { proposal } = props
  const numbers = new Intl.NumberFormat(language)
  const cost =
    proposal.costUsd === null
      ? null
      : new Intl.NumberFormat(language, {
          style: 'currency',
          currency: 'USD',
          minimumFractionDigits: 2,
          maximumFractionDigits: 4,
        }).format(proposal.costUsd)
  const absolute = formatDateTime(language, proposal.createdAt)
  return (
    <Flex
      as="p"
      wrap="wrap"
      columnGap="14px"
      rowGap="2px"
      mt="18px"
      pt="12px"
      borderTopWidth="1px"
      borderTopStyle="dashed"
      borderColor="border"
      fontFamily="mono"
      fontSize="12px"
      color="fg.muted"
    >
      <chakra.time dateTime={proposal.createdAt} whiteSpace="nowrap">
        {t('footer.analysed', { time: absolute })}
      </chakra.time>
      <span>{t('footer.prompt', { version: proposal.promptVersion })}</span>
      <span>{t('footer.model', { alias: proposal.modelAlias })}</span>
      <span>
        {proposal.providerModel === null
          ? t('footer.providerModelUnknown')
          : t('footer.providerModel', { model: proposal.providerModel })}
      </span>
      <span>
        {t('footer.tokens', {
          input: numbers.format(proposal.inputTokens),
          output: numbers.format(proposal.outputTokens),
        })}
      </span>
      {cost !== null && <span>{t('footer.cost', { cost })}</span>}
    </Flex>
  )
}

/**
 * A triage proposal as support staff weigh it: the category, priority and team it
 * proposes beside the ticket's own, or beside what a person `decided` when it is a shadow
 * proposal that has been compared (the team by its name, which is unique), why the proposal waits for a person, the
 * rationale and what it drew on, and the model call behind it in a quiet footer.
 * `brief` stops after the ledger and the review reasons, which it names without their
 * sentences: a queue entry that is not open. The ledger sets its three rows side by side
 * once it is wide enough (a container query on its own width, since the docked chat narrows
 * the page without changing the window) and stacks them otherwise.
 */
export function TriageProposalView(props: {
  proposal: TriageProposal
  current: TicketValues
  decided?: PersonsValues
  brief?: boolean
}) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const { proposal, brief } = props
  const person = props.decided
  const decided = person !== undefined
  const current = person ?? props.current
  const teamName = person ? person.team : (props.current.team?.name ?? null)
  const teamDiffers = person
    ? proposal.team.name !== person.team
    : proposal.team.id !== props.current.team?.id
  const notSet = t('ledger.notSet')
  return (
    <>
      {/* Reaches 10px past the text column, so the terms line up with the parts below and a Tone row overhangs. */}
      <Box mx="-10px" containerType="inline-size" containerName="ledger">
        <Stack
          as="dl"
          gap="4px"
          my="0"
          fontSize="15px"
          css={{
            [LEDGER_BESIDE]: { flexDirection: 'row', '& > *': { flex: '1 1 0', minW: '0' } },
          }}
        >
          <LedgerRow
            term={label(tCommon, FIELD_KEYS, 'CATEGORY')}
            proposed={label(tCommon, CATEGORY_KEYS, proposal.category)}
            current={
              current.category === null ? notSet : label(tCommon, CATEGORY_KEYS, current.category)
            }
            differs={proposal.category !== current.category}
            decided={decided}
          />
          <LedgerRow
            term={label(tCommon, FIELD_KEYS, 'PRIORITY')}
            proposed={label(tCommon, PRIORITY_KEYS, proposal.priority)}
            proposedStyle={priorityEmphasis(proposal.priority)}
            current={label(tCommon, PRIORITY_KEYS, current.priority)}
            differs={proposal.priority !== current.priority}
            decided={decided}
          />
          <LedgerRow
            term={label(tCommon, FIELD_KEYS, 'TEAM')}
            proposed={proposal.team.name}
            current={teamName ?? notSet}
            differs={teamDiffers}
            decided={decided}
          />
        </Stack>
      </Box>

      {brief ? (
        <Box mt="12px">
          <ReviewReasons reasons={proposal.reviewReasons} mode={proposal.mode} brief />
        </Box>
      ) : (
        <Box mt="18px">
          <PartLabel>{t('reviewReasons')}</PartLabel>
          <ReviewReasons reasons={proposal.reviewReasons} mode={proposal.mode} />
        </Box>
      )}

      {!brief && (
        <>
          <Box mt="18px">
            <PartLabel>{t('rationale')}</PartLabel>
            {/* Written by the model in English whatever the ticket's language. */}
            <Text lang="en" fontSize="14px" overflowWrap="anywhere" textWrap="pretty">
              {proposal.rationale}
            </Text>
          </Box>

          {proposal.sources.length > 0 && (
            <Box mt="18px">
              <PartLabel>{t('sources')}</PartLabel>
              <Stack as="ul" gap="6px" listStyleType="none" m="0" p="0" fontSize="14px">
                {proposal.sources.map((source) => (
                  <Box as="li" key={`${source.kind}:${source.id}`} overflowWrap="anywhere">
                    <SourceLink
                      source={{
                        kind: source.kind,
                        sourceId: source.id,
                        title: source.title,
                        headings: [],
                      }}
                    />
                  </Box>
                ))}
              </Stack>
            </Box>
          )}

          <ModelFootnote proposal={proposal} />
        </>
      )}
    </>
  )
}
