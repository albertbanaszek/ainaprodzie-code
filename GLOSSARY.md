# Retrofit Support

Customer support for a fictional SaaS project management product: customers report problems and questions as tickets, and support staff handle them across all organizations.

## People and organizations

**Organization**:
A customer company of the SaaS product; the boundary of what its customers may see.
_Avoid_: Tenant, company, account

**Customer**:
A person who belongs to exactly one organization and raises tickets on its behalf.
_Avoid_: User, client, end user

**Support staff**:
A person on the support side who belongs to exactly one team and handles tickets of every organization; never also a customer.
_Avoid_: Agent, operator, admin

**Team**:
A named group of support staff responsible for one area of the product, such as Identity, Projects or Billing.
_Avoid_: Group, queue, department

## Tickets

**Ticket**:
One customer request — a question, a bug or a feature request — raised within an organization and tracked until it is closed.
_Avoid_: Issue, case, request

**Reference number**:
The ticket's human-facing identifier, such as RET-1042, unique across all organizations.
_Avoid_: Ticket ID, ticket number, key

**Assignee**:
The one member of the ticket's team currently responsible for it; a ticket may have none.
_Avoid_: Owner, handler

**Public comment**:
A message on a ticket that both the customer's organization and support staff can read.
_Avoid_: Reply, message

**Internal note**:
A message on a ticket that only support staff can read.
_Avoid_: Private comment, hidden comment

**Related ticket**:
A ticket linked to another because they concern the same problem; the link reads the same from both sides and may cross organizations.
_Avoid_: Linked issue, sibling

**Potential duplicate**:
A ticket flagged as possibly reporting the same thing as an earlier one; the flag points from the later ticket to the earlier.
_Avoid_: Duplicate, copy

**Audit history**:
The record of every change to a ticket's fields and links: who changed which field, when, and its previous and new value.
_Avoid_: Changelog, activity log, timeline

**Allowed action**:
Something a person may do to a ticket in its current status, such as commenting, closing or linking it; decided by who they are and the ticket's status, never by what they would send.
_Avoid_: Permission, capability, available operation

**Refusal**:
Why a person may not take an action on a ticket now: they cannot see the ticket, the action is not for them, the ticket's status rules it out, the ticket changed since they read it, or what they sent is invalid.
_Avoid_: Denial, rejection, error

**Proposed action**:
A new ticket, a close, a public comment or an internal note that the chat has prepared at a person's request; it happens only once that same person confirms it.
_Avoid_: Draft, pending operation, suggestion

**Escalation**:
Handing a ticket to engineering, finance or a team lead under the support handbook's rules.
_Avoid_: Hand-off, transfer

## Status

**Waiting for customer**:
The status of a ticket where support staff have asked the customer something and await the answer.
_Avoid_: On hold, pending

**Resolved**:
The status of a ticket for which support staff have given a resolution that the customer has not yet confirmed or closed.
_Avoid_: Done, fixed

**Closed**:
The final status of a ticket, set by its customer or by support staff after resolution.
_Avoid_: Archived, finished

## Knowledge base

**Knowledge base**:
The articles and the resolutions of resolved and closed tickets that answers draw on.
_Avoid_: KB, wiki, documentation

**Article**:
A text written by support staff, such as a page of product documentation, an FAQ or a support rule, with a title, a collection, an update date and a visibility.
_Avoid_: Document, page, entry

**Collection**:
The kind of writing an article belongs to, such as Product documentation, FAQ or Support handbook.
_Avoid_: Category, type, source

**Visibility**:
Who may read an article: everyone (public), support staff only (internal), or one organization's customers and support staff (organization).
_Avoid_: Access level, permission, scope

**Audience**:
The readers the knowledge base is searched or read for: support staff, support staff working on one organization's ticket, or the customers of one organization.
_Avoid_: Viewer, reader, user

**Source**:
An article or a ticket's resolution that an answer draws on, shown beside the answer.
_Avoid_: Reference, context

**Close match**:
A source a search found near enough to the question to be read as an answer to it.
_Avoid_: Hit, relevant result

**Loose match**:
A source a search found near the question but not close to it: a lead to check, not an answer.
_Avoid_: Weak match, low score, partial match

**Citation**:
The number in an answer's text, such as [2], that points at one of the answer's sources.
_Avoid_: Footnote, reference

**Superseded article**:
An article that a newer article names as the one it replaces; while the newer article is in the knowledge base, answers no longer draw on the old one.
_Avoid_: Outdated article, deprecated article, old version

## Service level

**SLA**:
The time an organization is allowed to wait for the first response on each of its tickets, measured continuously, 24/7.
_Avoid_: Response time, target

**SLA addendum**:
An article that sets the support terms agreed with one organization where they differ from the standard ones, such as a stricter priority rule or an escalation contact; only that organization's customers and support staff may read it.
_Avoid_: Contract, custom SLA, individual SLA

**First response**:
The first public comment by support staff on a ticket.
_Avoid_: First reply, first contact

**Waiting time**:
The time from a ticket's creation to its first response; for a ticket closed without one, to its closing; otherwise to now.
_Avoid_: Age, idle time, time in status

**Response deadline**:
The ticket's creation time plus its organization's SLA.
_Avoid_: Due date, SLA deadline

**SLA breach**:
A ticket whose waiting time ends, or so far runs, past its response deadline.
_Avoid_: Overdue, late ticket

**Unanswered customer comment**:
A customer's public comment that is the latest public comment on a ticket in progress after its first response: support staff owe the next public comment. Before the first response the waiting time measures that wait instead.
_Avoid_: Customer reply, follow-up, new message

## Chat

**Placeholder**:
The numbered stand-in, such as `<PERSON_1>`, that the chat's model reads instead of a person's name; the user reads the name. It is the form a pseudonym takes: one person has one placeholder throughout a conversation.
_Avoid_: Mask, tag, token

**Lookalike**:
A text with the form of a placeholder that the chat did not give out, such as `<PERSON_1>` in a pasted log; the model reads it under a placeholder of its own, and the user reads it back as written.
_Avoid_: Fake placeholder, escaped placeholder

**Reasoning**:
The provider's summary of what the model thought through before the answer, not the model's raw thoughts.
_Avoid_: Thoughts, chain of thought

**Turn**:
One question and everything the chat does to answer it: its model calls and its tool calls, up to the answer or a failure.
_Avoid_: Request, exchange, round

**Turn budget**:
The most the model calls of one turn may cost, in US dollars.
_Avoid_: Cost cap, token budget

**Prompt variant**:
The system prompt of one question: the common part and the part for the tools the question is given, which are a customer's, support staff's, or none while the chat actions are stopped.
_Avoid_: Role prompt, prompt template

**Chat actions**:
The changes the chat makes to tickets for the person asking: assignments, made at once, and proposed actions, made once that person confirms them. Support staff can stop them; while they are stopped, the chat still reads tickets and answers.
_Avoid_: Chat writes, agent actions

## Triage

**Triage**:
The analysis of a newly raised ticket that proposes its category, priority and team.
_Avoid_: Classification, routing, sorting

**Triage state**:
Where a ticket's triage stands: pending analysis, analyzing, awaiting review, completed or failed; apart from the ticket's status.
_Avoid_: Triage status

**Triage proposal**:
The category, priority and team a triage proposes for a ticket, with its rationale and sources.
_Avoid_: Suggestion, prediction, proposed action

**Triage mode**:
How far triage reaches for an organization: stopped, shadow, review or automatic, in that order.
_Avoid_: Kill switch, dry run, rollout stage

**Triage ceiling**:
The highest triage mode any organization works in; the lower of an organization's mode and the ceiling applies.
_Avoid_: Global mode, master switch

**Applying mode**:
The lower of an organization's triage mode and the triage ceiling: the mode its tickets are actually triaged in.
_Avoid_: Effective mode, current mode, resulting mode

**Clear-cut proposal**:
A triage proposal with no review reason, applied to the ticket without a person in automatic mode.
_Avoid_: Confident proposal, auto-approved proposal

**Review reason**:
Why a triage proposal waits for a person: a doubt the triage raised about the ticket, a critical priority, no close match, or an assignee in another team than the proposed one.
_Avoid_: Escalation reason, flag

**Review**:
Support staff's decision on a triage proposal: approve it, correct it, or dismiss it.
_Avoid_: Approval, moderation, rejection

**Review queue**:
The triage proposals awaiting review, the one that has waited longest first.
_Avoid_: Approval queue, inbox, backlog

**Reviewer**:
The support staff member who took a triage proposal for review.
_Avoid_: Approver, owner

**Time awaiting review**:
The time since a triage proposal began waiting for review.
_Avoid_: Waiting time, queue time

**Triage outcome**:
How a completed triage ended: its proposal was applied automatically, approved, corrected, dismissed, overridden or kept in shadow.
_Avoid_: Result, resolution

**Overridden proposal**:
A triage proposal discarded because a person changed the ticket's category, priority or team, or resolved or closed it, after the analysis.
_Avoid_: Superseded proposal, stale proposal

**Shadow proposal**:
A triage proposal kept only to be compared with what a person decided; never applied and never in the review queue.
_Avoid_: Dry-run proposal, silent proposal

**Person's values**:
The category, priority and team a ticket has right after a person first gives it a team; what a shadow proposal is compared with. The triage account is not a person.
_Avoid_: Human values, ground truth

**Agreement**:
The share of compared shadow proposals whose category, priority or team equals the person's.
_Avoid_: Accuracy, match rate
