# Triage is a fixed workflow, not an agent

Triage runs the same steps in code for every newly raised ticket:

1. It masks the ticket's title and description by type through the shared Presidio client (knowledge ADR 0009).
2. It searches the knowledge base once with the masked text, for the ticket's organization (see below), and keeps the close matches (knowledge ADR 0011). It masks them like the ticket, because a resolved ticket's text is a customer's too.
3. It reads the SLA addenda of the ticket's organization from the knowledge base, each in full (see below), and masks them in the same step as the close matches: an addendum names the organization's escalation contact.
4. It reads the teams and their descriptions of responsibilities from the database.
5. It asks the model once for a triage proposal. The prompt holds the prioritization rules and the escalation rules in full, the teams, the organization's SLA addenda in full, the close matches and the masked ticket. The ticket, the addenda and the close matches stand in blocks of the application's, and their text cannot close a block or open one: its `<` is escaped, but for the masks, so a customer cannot forge a source or a rule.
6. It validates the answer, with at most one repair call (triage ADR 0004).
7. It decides between review and automatic application (triage ADR 0005).

The model chooses no steps and calls no tools.

The reason is the shape of the task. Triage has a fixed input, one ticket, and a fixed output: a category, a priority and a team with a rationale. Nothing it could find changes which steps come next. A fixed workflow therefore:

- costs one model call, or two with the repair, for every ticket;
- has steps that each have a test without a model;
- lets an evaluation tell a retrieval miss from a classification miss;
- leaves the instructions in a ticket's description no tool to reach.

Lessons 1 to 3 built the tool loop (chat ADR 0004, chat ADR 0011), so the lesson's point here is the other half of the agenda's question: when an agent is not needed. An agent would pay off once the steps depend on what was found. Examples are reading the customer's other tickets when the description refers to them, or asking the customer a question before proposing anything.

The prioritization and escalation rules are policy, not context, so they are in every prompt rather than retrieved. A search could miss them, and a proposal that ignores the policy cannot be argued with. The search is made for a third audience of the knowledge base, support staff working on one organization's ticket: public, internal and that organization's chunks (knowledge ADR 0001). Support staff as an audience read every organization's chunks, and with them another organization's SLA addendum could decide a ticket's priority. Resolved tickets are sources of the knowledge base already, so similar tickets need no step of their own.

An organization's SLA addendum is policy too: it can set a stricter priority rule for that organization. A search finds what a ticket is about, and the addendum is about who raised it, so a ticket's text is rarely near it. The evaluation showed the miss (triage ADR 0006): for the very ticket Globex's rule was written for, the addendum's section was only a loose match, and the model never read it. Every analysis therefore reads the articles of the collection `SLA addenda` for the search's audience (knowledge ADR 0001) and gives each one whole, its sections under their headings, as a source at the top of the request's sources, ahead of the close matches or of the sentence that there is none. With several addenda, all are given, in the order of their ids. An answer may cite an addendum like any other source it was given. The collection's name is triage's configuration, beside the two rule files.

## Considered Options

- **An agent with tools** to search the knowledge base, read the ticket and find similar tickets, deciding itself how often to search. This was rejected for the reasons above. Its cost and its steps vary per ticket, and a prompt injection in the description reaches a model that holds tools.
- **Both, compared by the evaluation.** This was rejected because it doubles what the lesson builds for a comparison whose outcome the slides can show from the chat's experience.
- **The rules retrieved like any other article.** This was rejected because the policy would then reach the model only when the ticket's words happened to be near it.
- **The SLA addendum retrieved like any other article.** This was the first design, and the evaluation rejected it: in seven runs of eight on the earlier prompt version (triage ADR 0006), the ticket the addendum makes critical was proposed as normal or high, without a review reason.
- **The SLA addendum in the system prompt, as the two rules are.** This was rejected because the system prompt is the same text for every analysis (chat ADR 0008), and the addendum differs by organization.
- **Searching as support staff, as knowledge ADR 0001 first planned.** This was rejected because of the foreign SLA addendum above.

## Consequences

- An addendum is given in full, with no limit on its length, and masked again on every analysis, without a cache. The demo's addenda are four short sections. One that grows to a contract's length needs another answer, such as only the sections that set priorities: it costs tokens on every ticket of its organization, and it is masked in one call that Presidio has to answer within the masker's timeout, or the analysis is delayed.
- Every article of the collection `SLA addenda` that the search's audience may read reaches the model, so an internal or public article filed there is given for every ticket, of every organization.
- Polish tickets pay for the masking twice. Presidio's English model tags Polish words as people (knowledge ADR 0008), so the search for a Polish ticket finds less and the model reads the same damaged text. The chat avoids this because the model writes its query in English. Triage has no such step, and adding one would show the model the unmasked text or the same damaged one. The evaluation's Polish cases (triage ADR 0006) measure the cost. A ticket left without a close match waits for review (triage ADR 0005), so the error goes to a person.
- Triage calls a LiteLLM alias of its own, `triage`, in the app's access group (chat ADR 0002), without streaming. On `lesson-4` it points at the chat's model. The alias names the task, so the cost of triage is counted apart from the chat's, and choosing another model for it is `lesson-5`'s, where a model per task is taught (triage ADR 0006, "Triage's model").
- The system prompt is a static prefix versioned by its hash (chat ADR 0008): the instructions followed by the two rules, so a changed rule is a new version too. The version is stored on each proposal so that a later version can be compared with this one.
- Every analysis is one trace: a root span with a span each for the masking, the retrieval, every model call, the validation and the write. Each span carries the prompt version (`retrofit.prompt.version`, the chat's key) and the model alias (`retrofit.model.alias`), and the proposal stores the trace's id, so a later review decision can be recorded on that trace and filtered by prompt version. The texts go under the attribute names the chat's traces use, which are the ones the exporter masks before a batch leaves the app (chat ADR 0007), and the trace leaves only while the app's traces are switched on (chat ADR 0015). Triage sends no `traceparent`, so LiteLLM's span of a triage call is a trace of its own, found by the call's metadata (the prompt's name and version and the ticket's reference number); joining it needs the chat's switch (chat ADR 0015), which triage does not read.
