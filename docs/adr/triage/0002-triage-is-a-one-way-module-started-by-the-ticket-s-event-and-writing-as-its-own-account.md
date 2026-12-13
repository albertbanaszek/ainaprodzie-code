# Triage is a one-way module, started by the ticket's own event and writing as its own account

Triage lives in its own package `app.retrofit.triage` and in `frontend/src/features/triage`, with its own changelog files and i18n bundle. The dependency runs one way, as chat ADR 0001 and knowledge ADR 0001 set it: triage depends on the tickets, the knowledge base, organizations, personal data and the Phoenix client (`app.retrofit.phoenix`, which the chat shares), and none of them imports triage. The app has to build and run with triage removed. Triage's footprint outside its folders is these seams:

- a domain event the ticket package publishes when a ticket is raised, `TicketRaised`, which knows nothing about triage;
- two reads of `TicketQueries` for a caller that is not the ticket page: a ticket with its row locked, for the check before a proposal is applied (triage ADR 0005), and the tickets of a list of references in one query, for the review queue. The merge patch `TicketCommands.update` is public for the same caller;
- the knowledge base's audience for one organization, and its read of a collection's articles in full, through which triage reads the SLA addenda (triage ADR 0001, knowledge ADR 0001);
- the `triage` alias in `litellm/config.yaml`;
- the dev changeset with the triage account and the demo data;
- the review queue's navigation entry and route, and the triage panel on the ticket page, for support staff only.

Triage listens to the event before the commit and creates the ticket's triage state, pending analysis, in the same transaction. A ticket and its triage state therefore exist together or not at all, and a crash right after the commit loses no ticket's triage. Only tickets raised from now on are triaged, from the form and from the chat's ticket-raising tool alike. The seeded tickets RET-1001 to RET-1050 have no triage state. The five the demo data adds for the review queue are seeded with theirs.

Triage writes as a support staff account of its own, "Retrofit Triage", which cannot sign in. Its writes go through `TicketCommands` and the ticket policy like anyone's (ADR 0002), and the audit history names it as the author of what it changed. Support staff can therefore tell the AI's changes from people's without a new kind of entry. What a reviewer approves or corrects is written as that reviewer, not as the account (triage ADR 0005). Looking the account up without a session needs a refusal in its own terms (#45): the caller lookup refuses a disabled or unknown user with the user id, and the web layer maps that to the same 401 as before and ends the session.

## Considered Options

- **Triage polling for tickets without a triage state.** This was rejected because it needs a scan of the ticket table outside `TicketQueries` (ADR 0001) on every tick, and the moment a ticket was raised would be inferred rather than stated.
- **Listening after the commit, or asynchronously.** This was rejected because a stop between the ticket's commit and the triage state's insert loses that ticket's triage for good.
- **A triage column on the ticket table.** This was rejected because the ticket package would then know about AI, which the one-way dependency rules out.
- **A system caller without an account.** This was rejected because the ticket policy and the audit history would need a branch for a caller who is not a person, and the audit history's author would have no name.

## Consequences

- The account is enabled, because the caller lookup refuses a disabled user, and has no password that a login accepts.
- Triage of tickets raised before it existed, and triage again after a person edits the ticket's fields, are out of scope. A changed title or description is the one change that triggers another analysis (triage ADR 0005).
