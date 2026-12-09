# Review reasons decide what is applied, and a triage proposal is invalidated by its fields

In automatic mode, a triage proposal waits for review when it has a review reason. Review mode holds every proposal for a person and shadow mode keeps every proposal to itself (triage ADR 0009 and 0010); the review reasons are computed in every mode. A review reason is:

- any doubt the triage raised (triage ADR 0004);
- a critical priority;
- no close match in the knowledge base. A section of the prioritization or escalation rules, or of an SLA addendum of the ticket's organization, does not count: the model is given all of them in full for every ticket (triage ADR 0001), so a ticket near nothing else is still a guess;
- an assignee in another team than the proposed one. The assignee is a member of the ticket's team, so a ticket that changes its team loses them, and a person who took a ticket is not removed from it without a person.

In automatic mode a proposal without one is clear-cut and is applied automatically, as one merge patch of category, priority and team through `TicketCommands` (ADR 0002), written as the triage account (triage ADR 0002). A changed customer category or a high priority does not on its own make a proposal wait.

On review, support staff approve the proposal, correct any of its three values and apply them, or dismiss it with a short reason. Approving and correcting write the same patch as the reviewer. A patch that moves the ticket to another team removes its assignee, as the same edit on the ticket page does. A correction that changes none of the three values is an approval: counted as a correction, an unchanged proposal would look like a miss to everything that later measures how often the triage was right. Triage never changes the ticket's status, and a change of fields is not a first response, so the SLA measures what it measured before.

A completed triage records how it ended, its outcome: applied automatically, approved, corrected, dismissed, overridden or, for a proposal that shadow mode kept to itself, shadow (triage ADR 0009). The outcome is on the triage state. The reviewer's decision (who decided, when, the values applied or the reason of the dismissal) is on the proposal, beside what was proposed and never over it.

The reason for review reasons is where mistakes cost most. A critical ticket set wrong is the expensive error, and a proposal made without a close match is a guess. Automatic application lands after the evaluation that measures how often a proposal that needed a person was caught (triage ADR 0006), so that only what was measured is automated.

Before applying, automatically or on approval, triage locks the ticket's row and compares fields, not versions:

| Since the analysis | Result |
|---|---|
| The title or description changed | The proposal is discarded and the triage returns to pending analysis, because it was made for another text. |
| A category, priority or team differs from the value recorded at the analysis, or the ticket was resolved or closed | The proposal is overridden: nothing is applied and the triage is completed. |
| Anything else, such as a comment or a new assignee | The proposal is still valid. |

A ticket that meets the first two rows at once is overridden, not analysed again: a new analysis would be made against the values the person chose and could propose over them.

This departs from ADR 0003, which detects a conflict by the ticket's version. A comment raises the version, so a version check would discard nearly every proposal waiting in the queue, although nothing it decides on had changed. The proposal therefore records what it was made against, the ticket's title, description, category, priority and team, and those are what it checks. The write itself still follows ADR 0003: the patch goes to `TicketCommands.update` with the version read under the lock as its `If-Match`.

Automatic application makes the same check right after the analysis, in the transaction that stores the proposal: the model call takes seconds, and a person can change the ticket meanwhile. A ticket whose category, priority or team a person changed during the analysis keeps their values and its triage is completed as overridden. One whose text changed is analysed again. The proposal stays as history in both cases.

Whether a proposal is clear-cut is decided once, in that transaction, with the ticket's row locked. The analysis names the review reasons its answer and its search show. The assignee's review reason is read from the ticket as it is when the proposal is stored, not as the analysis read it: a ticket that was assigned during the analysis, in another team than the proposed one, awaits review with that reason and is not changed, and one whose assignee left during the analysis has no such reason.

A refused application is not rolled back with the request. The triage is completed as overridden, or returned to pending analysis, and that is committed. The reviewer is then answered `409` with what became of the proposal (`triage/overridden`, `triage/needs-analysis-again`).

## Considered Options

- **Every proposal waits for review.** This was rejected because the requirements ask for clear-cut decisions to be applied, and the queue would hold every ticket.
- **A confidence threshold.** This was rejected in triage ADR 0004.
- **The ticket's version, as ADR 0003.** This was rejected for the reason above.
- **Applying only the fields a person has not changed.** This was rejected because the remaining fields were proposed together. A team chosen for a bug no longer fits once a person has made it a question.
- **A new analysis after any change.** This was rejected because a comment would cost a model call and replace a proposal someone may be reviewing.
- **Overriding the proposal of an assigned ticket.** This was rejected because taking a ticket decides who works on it, not its category, priority or team, and a reviewer could then no longer approve the move.
- **Keeping the assignee when triage moves the ticket.** This was rejected because the assignee is a member of the ticket's team in the database too, so the ticket would hold an assignee its new team does not have.

## Consequences

- Taking a proposal records its reviewer for everyone to see and blocks nobody: a colleague may take it over or decide it. A second decision on a decided proposal is refused by the triage state (`triage/not-awaiting-review`), which every decision reads under a lock on the state's row, so two decisions sent at once follow each other.
- A decision names the proposal the reviewer read. When a later analysis has replaced that proposal, the decision is refused rather than applied to a proposal nobody looked at.
- A decision is idempotent by its shape (ADR 0003): the same decision again, on the proposal it already decided, answers the triage as it stands.
- The review reasons are those the proposal was stored with. A ticket assigned while its proposal already waits for review for another reason does not gain the assignee's review reason, and approving that proposal removes the assignee like any change of team.
- The proposal and the reviewer's decision are stored apart. Every correction is therefore a labelled case that `lesson-5` can measure production against and add to the evaluation.
