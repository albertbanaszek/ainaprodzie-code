# A shadow proposal is compared with what a person first decided, and is hidden until then

In shadow mode (triage ADR 0009) triage analyses a ticket and keeps its proposal to itself, and support staff sort the ticket by hand as before. The app then holds two answers for the ticket, triage's and the person's, and how often they agree is what justifies moving an organization from shadow to review.

**Hidden until compared.** The ticket page's triage panel shows the triage state and that a proposal is kept in shadow, and the triage endpoint returns no value, rationale or source of it. A reviewer who sees a proposal is anchored by it, so the person's values would drift towards the proposal and the agreement would measure their trust in triage, not triage. The hiding is the endpoint's, not the panel's, because a value the API returns is not hidden. It covers the app: Phoenix holds the trace of every analysis (triage ADR 0001) and is outside the app's permissions (triage ADR 0007). After the comparison the endpoint returns the proposal with its values, rationale and sources, and the person's three values beside them, and the panel shows both and marks the fields that differ.

**The comparison point is the first time a person gives the ticket a team.** The person's values are the category, priority and team the ticket has right after that change. A ticket arrives with the customer's category at most, the default priority and no team, so a team is the first sign that a person has sorted the ticket, and the other two values are then what they chose or left. The comparison is not taken from:

- **The values when the ticket closes.** A ticket stays open for days, and by then its priority has moved for reasons that have nothing to do with the proposal, such as a customer's reply or an escalation. An open ticket would also have no comparison for as long as it stays open.
- **The values now.** They move with every later change, so the same proposal would agree today and differ tomorrow, and the numbers would change after the fact.

A later change of the ticket therefore moves nothing.

A person is anyone but the triage account, whose changes the audit history names (triage ADR 0002) and which only writes values triage proposed. An assignment that the chat makes on a support staff member's request counts: the chat writes as the signed-in user (chat ADR 0011), so the audit history names that member.

**Read from the audit history, with no new event.** The values are read from the ticket's audit history, which the ticket package's read side returns with the ticket (`TicketQueries`, ADR 0001), when the numbers or the ticket are read. The ticket package publishes no event for it and does not learn about triage (triage ADR 0002). The history records each change as text, the team by its name, and the customer's category is no entry of its own: a ticket's creation is one entry that carries its title. The values right after the comparison point are therefore the ticket's present values with the changes after that point taken back: for the category and the priority, the old value of the first later change of that field; for the team, the name the change that gave it carries. The entries of one change share one instant, so a category or priority set in the same change as the team is part of the comparison point. A change that only clears the team gives none, so the point is the first change by a person that sets a team. The history is also why the comparison point may lie before the proposal: a person who sorts the ticket while the analysis runs is compared like any other, and the handler of an event at the change would find no proposal to attach the person's values to.

**A category the person left empty differs from the proposed one.** A customer may raise a ticket with no category, and the person may leave it so. Triage always proposes one, so an empty category is a value of the person that no proposal equals: it counts as a miss in the category's agreement, because a person who gave the team and priority and chose no category has decided something triage did not. The comparison treats the team by its name, as the history spells it, and the name is unique; a team renamed since the comparison point therefore differs from the proposal, which the history cannot tell apart.

**A shadow proposal that is not compared yet is not a miss.** A ticket no person has given a team is counted as not compared yet, and stays so for as long as that is true, a closed ticket included. An unsorted backlog is not disagreement, and counting it as one would lower the numbers by the tickets people have not reached.

**Agreement is the share of compared proposals whose value equals the person's, per field.** There are three shares, one each for the category, the priority and the team, so each is a number that can be named, and support staff see which field triage gets wrong. One share for the whole proposal would hide which field is wrong. For the priority the numbers also count the proposals that were off by exactly one step of low, normal, high and critical, because a miss by one step costs less than one across the scale (triage ADR 0006 scores the priority as an ordinal for that reason). The numbers also count how many shadow proposals had a review reason, which is how big the review queue would be if the organization moved to review.

**The numbers are split by prompt version.** Each proposal records the version of the prompt that made it (chat ADR 0008), so a version that made triage worse shows in a row of its own and an average cannot hide it.

**No gauges.** The numbers are not Micrometer gauges in `/actuator/metrics`. They need the audit history of each shadow ticket, which a gauge would read again at every read of an endpoint that any support staff member may open. Nothing watches those gauges (triage ADR 0008), and the decision is made on the page, beside the control that changes the mode. The completed triages of outcome shadow are counted by `triage.completed`, which counts proposals, not agreement.

## Considered Options

- **Showing the proposal at once, beside the ticket.** This was rejected for the anchoring above. It also makes an organization's shadow an early review mode with no one deciding.
- **The values when the ticket closes**, or **the values now.** These were rejected for the reasons above.
- **The first change of any field.** This was rejected because a person who raises a priority and does nothing else has not sorted the ticket, and a customer's own category is already there.
- **An event the ticket package publishes at each change, or a copy of the values on triage's side.** This was rejected because `TicketRaised` is the only event triage needs from the ticket package (triage ADR 0002), where the fact had no other source. Here the audit history already holds it, and a second source would write to triage's table inside every ticket's transaction for a measurement.
- **A shadow proposal not compared counted as a miss.** This was rejected for the reason above.
- **One agreement for the whole proposal.** This was rejected for the reason above.
- **Gauges for agreement.** This was rejected for the reason above.

## Consequences

- A shadow proposal of a ticket nobody gives a team is never shown, in the app. A person who sorts by changing the priority alone does not start a comparison.
- The numbers are read when the page is, from triage's tables and the ticket package's read side.
- Moving an organization up changes how its next tickets are analysed. Its shadow proposals stay shadow proposals, in the numbers and out of the queue (triage ADR 0009).
- The numbers read one ticket, with its comments and audit history (`TicketQueries.find`), for each ticket that has a shadow proposal, on every read of `GET /api/triage/numbers`. The cost grows with the shadow tickets of the whole app, not with a page, and the reads are queries one after another (`backend/queries.md`, "Avoid N+1"). The ticket package has no read of many audit histories, and a bulk one is a change there, in a package earlier lessons own, that this lesson does not make. It is acceptable while the shadow tickets are few, as in the demo data and for an organization that has just been brought in. It stops being acceptable when the page's read takes noticeably long, and then the answer is a bulk read of audit histories by reference in `TicketQueries`, beside `summaries`, or the person's values stored once a ticket is compared.
