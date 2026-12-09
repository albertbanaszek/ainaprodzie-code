import { useId, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Box, Button, chakra, Flex, Grid, VisuallyHidden } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { FieldSelect, FieldTextarea, FormField } from '../../components/ui/form-field.tsx'
import { useSession } from '../auth/use-auth.ts'
import { useTeams } from '../organization/use-organization.ts'
import {
  CATEGORIES,
  CATEGORY_KEYS,
  FIELD_KEYS,
  label,
  PRIORITIES,
  PRIORITY_KEYS,
} from '../tickets/ticket-labels.ts'
import type { TicketCategory, TicketPriority } from '../tickets/use-tickets.ts'
import { fieldCode, fieldMessage, problemMessage } from './triage-problems.ts'
import { useTriageAction, type TriageAction } from './use-triage-action.ts'
import type { Reviewer, TriageProposal } from './use-triage.ts'

/** How a review ends. */
export type Decision = 'approve' | 'correct' | 'dismiss'

/** What a dismissal's reason may hold, as the contract states it. */
const REASON_MAX_LENGTH = 500

type Form = 'correct' | 'dismiss'

/**
 * What support staff do with a proposal awaiting review: take it, so colleagues see who is on
 * it, and decide it. Approve applies the proposal as it stands and is the one filled button.
 * Correct and Dismiss unfold their form downward under the buttons, one at a time; the focus
 * moves into the form as it opens and back to its button on Cancel. Taking blocks nobody: anyone may
 * still decide, and a colleague's proposal is taken over. Every button is disabled while an
 * action runs and once a decision is taken, until the surface drops these controls.
 *
 * A refusal or a failure is handed to `onProblem`, since the controls may be gone by the time
 * the triage is read again; only what is wrong with a field shows under the field. Key it by
 * the proposal, so a newer analysis starts the forms over.
 */
export function TriageDecisions(props: {
  reference: string
  proposal: TriageProposal
  reviewer: Reviewer | null
  /** The server took the decision: the review is over. */
  onDecided: (decision: Decision) => void
  /** Why an action was refused or failed, or `undefined` once a new action starts. */
  onProblem: (message: string | undefined) => void
}) {
  const { t } = useTranslation('triage')
  const { t: tCommon } = useTranslation('common')
  const { reference, proposal } = props
  const id = useId()
  const session = useSession().data
  const userId = session?.id ?? ''
  const act = useTriageAction(userId, reference)
  const teams = useTeams(userId, session !== undefined)
  const [form, setForm] = useState<Form>()
  const [decided, setDecided] = useState(false)
  const [taken, setTaken] = useState(false)
  const [errors, setErrors] = useState<Partial<Record<string, string>>>({})
  const [category, setCategory] = useState<TicketCategory>(proposal.category)
  const [priority, setPriority] = useState<TicketPriority>(proposal.priority)
  const [teamId, setTeamId] = useState(proposal.team.id)
  const [reason, setReason] = useState('')
  const group = useRef<HTMLDivElement>(null)
  const correctButton = useRef<HTMLButtonElement>(null)
  const dismissButton = useRef<HTMLButtonElement>(null)
  const busy = act.isPending || decided
  const fieldId = (field: string) => `${id}-${field}`

  const openForm = (next: Form) => {
    setErrors({})
    setForm(form === next ? undefined : next)
  }

  const cancelForm = () => {
    const opener = form === 'correct' ? correctButton : dismissButton
    setForm(undefined)
    setErrors({})
    opener.current?.focus()
  }

  const refuse = (error: Error, fields: string[]) => {
    const messages: Partial<Record<string, string>> = {}
    for (const field of fields) {
      const code = fieldCode(error, field)
      if (code !== undefined) messages[field] = fieldMessage(t, code)
    }
    const first = fields.find((field) => messages[field] !== undefined)
    if (first === undefined) {
      props.onProblem(problemMessage(t, reference, error))
      return
    }
    setErrors(messages)
    document.getElementById(fieldId(first))?.focus()
  }

  const run = (action: TriageAction, fields: string[], onSuccess: () => void) => {
    props.onProblem(undefined)
    setErrors({})
    act.mutate(action, {
      onSuccess,
      onError: (error) => refuse(error, fields),
    })
  }

  const decide = (decision: Decision, action: TriageAction, fields: string[] = []) =>
    run(action, fields, () => {
      setDecided(true)
      setForm(undefined)
      props.onDecided(decision)
    })

  const take = () =>
    run({ kind: 'take' }, [], () => {
      setTaken(true)
      group.current?.focus()
    })

  const onCorrect = (event: FormEvent) => {
    event.preventDefault()
    decide(
      'correct',
      { kind: 'correct', request: { proposalId: proposal.id, category, priority, teamId } },
      ['category', 'priority', 'teamId'],
    )
  }

  const onDismiss = (event: FormEvent) => {
    event.preventDefault()
    if (reason.trim() === '') {
      setErrors({ reason: fieldMessage(t, 'field.required') })
      document.getElementById(fieldId('reason'))?.focus()
      return
    }
    decide('dismiss', { kind: 'dismiss', request: { proposalId: proposal.id, reason } }, ['reason'])
  }

  // The proposal's team is offered even before the teams load, or when they failed to.
  const teamOptions: Array<{ id: string; name: string }> = [...(teams.data ?? [])]
  if (!teamOptions.some((team) => team.id === proposal.team.id)) teamOptions.push(proposal.team)

  const mayTake = props.reviewer?.id !== userId

  return (
    <Box
      ref={group}
      role="group"
      aria-label={t('decisions.label', { reference })}
      aria-busy={act.isPending}
      tabIndex={-1}
      // Focused by the app after taking, not reached by Tab: a group is no control, so no ring.
      _focus={{ outline: 'none' }}
    >
      <VisuallyHidden aria-live="polite">
        {taken ? t('decisions.taken', { reference }) : undefined}
      </VisuallyHidden>
      <Flex wrap="wrap" gap="8px">
        <Button
          type="button"
          size="sm"
          colorPalette="accent"
          disabled={busy}
          onClick={() => decide('approve', { kind: 'approve', proposalId: proposal.id })}
        >
          {t('decisions.approve')}
        </Button>
        <Button
          ref={correctButton}
          type="button"
          size="sm"
          variant="outline"
          aria-expanded={form === 'correct'}
          disabled={busy}
          onClick={() => openForm('correct')}
        >
          {t('decisions.correct')}
        </Button>
        <Button
          ref={dismissButton}
          type="button"
          size="sm"
          variant="outline"
          aria-expanded={form === 'dismiss'}
          disabled={busy}
          onClick={() => openForm('dismiss')}
        >
          {t('decisions.dismiss')}
        </Button>
        {/* Last, so taking it (which removes the button) moves none of the decisions. */}
        {mayTake && (
          <Button type="button" size="sm" variant="ghost" disabled={busy} onClick={take}>
            {props.reviewer === null ? t('decisions.take') : t('decisions.takeOver')}
          </Button>
        )}
      </Flex>

      {form === 'correct' && (
        <FormShell
          onSubmit={onCorrect}
          submit={t('decisions.applyCorrection')}
          busy={busy}
          onCancel={cancelForm}
        >
          <Grid templateColumns="repeat(auto-fill, minmax(150px, 1fr))" gap="12px">
            <FormField
              id={fieldId('category')}
              label={label(tCommon, FIELD_KEYS, 'CATEGORY')}
              error={errors.category}
            >
              {(aria) => (
                <FieldSelect
                  {...aria}
                  autoFocus
                  value={category}
                  onChange={(event) => setCategory(event.target.value as TicketCategory)}
                >
                  {CATEGORIES.map((value) => (
                    <option key={value} value={value}>
                      {label(tCommon, CATEGORY_KEYS, value)}
                    </option>
                  ))}
                </FieldSelect>
              )}
            </FormField>
            <FormField
              id={fieldId('priority')}
              label={label(tCommon, FIELD_KEYS, 'PRIORITY')}
              error={errors.priority}
            >
              {(aria) => (
                <FieldSelect
                  {...aria}
                  value={priority}
                  onChange={(event) => setPriority(event.target.value as TicketPriority)}
                >
                  {PRIORITIES.map((value) => (
                    <option key={value} value={value}>
                      {label(tCommon, PRIORITY_KEYS, value)}
                    </option>
                  ))}
                </FieldSelect>
              )}
            </FormField>
            <FormField
              id={fieldId('teamId')}
              label={label(tCommon, FIELD_KEYS, 'TEAM')}
              error={errors.teamId}
            >
              {(aria) => (
                <FieldSelect
                  {...aria}
                  value={teamId}
                  onChange={(event) => setTeamId(event.target.value)}
                >
                  {teamOptions.map((team) => (
                    <option key={team.id} value={team.id}>
                      {team.name}
                    </option>
                  ))}
                </FieldSelect>
              )}
            </FormField>
          </Grid>
        </FormShell>
      )}

      {form === 'dismiss' && (
        <FormShell
          onSubmit={onDismiss}
          submit={t('decisions.dismissProposal')}
          busy={busy}
          onCancel={cancelForm}
        >
          <FormField
            id={fieldId('reason')}
            label={t('decisions.reason')}
            hint={t('decisions.reasonHint')}
            error={errors.reason}
          >
            {(aria) => (
              <FieldTextarea
                {...aria}
                autoFocus
                value={reason}
                rows={3}
                minH="76px"
                maxLength={REASON_MAX_LENGTH}
                onChange={(event) => setReason(event.target.value)}
              />
            )}
          </FormField>
        </FormShell>
      )}
    </Box>
  )
}

/** A decision's form, unfolded under the buttons: its fields, then its submit (outline: Approve stays the one filled button) and Cancel. */
function FormShell(props: {
  onSubmit: (event: FormEvent) => void
  submit: string
  busy: boolean
  onCancel: () => void
  children: ReactNode
}) {
  const { t } = useTranslation('triage')
  return (
    <chakra.form
      noValidate
      onSubmit={props.onSubmit}
      mt="14px"
      pt="14px"
      borderTopWidth="1px"
      borderTopStyle="dashed"
      borderColor="border"
    >
      {props.children}
      <Flex gap="8px" mt="14px">
        <Button type="submit" size="sm" variant="outline" disabled={props.busy}>
          {props.submit}
        </Button>
        <Button
          type="button"
          size="sm"
          variant="ghost"
          disabled={props.busy}
          onClick={props.onCancel}
        >
          {t('decisions.cancel')}
        </Button>
      </Flex>
    </chakra.form>
  )
}
