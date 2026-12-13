# A review decision is recorded as an annotation on the triage's trace

When a reviewer approves, corrects or dismisses a triage proposal, the app records that decision in Phoenix as an annotation on the trace of the analysis that made the proposal. The proposal keeps its trace id for this (triage ADR 0001), because the decision comes minutes or hours after the analysis ended.

The reason is that a review is the best quality signal triage gets, and without this it stays where nobody measures it. The decision is in the database and the audit history, and nobody reads triage traces one by one. With the decision on the trace, Phoenix answers how often reviewers accepted the proposals of a prompt version or a model, and which proposals they corrected.

The annotation is named `review`, its annotator kind is `HUMAN`, and its identifier is the proposal's id. Phoenix keeps one annotation per name, trace and identifier, so a decision sent again replaces the earlier annotation.

- **Label**: `approved`, `corrected` or `dismissed`, the triage outcome.
- **Score**: 1 for approved and 0 otherwise, so the annotation's mean in Phoenix is the acceptance rate. A correction of one field out of three is still 0: a share per field would make the mean a number nobody can name, and the metadata says which fields changed.
- **Explanation**: the reason of a dismissal. Support staff type it freely, so it is masked by the shared Presidio client (knowledge ADR 0009) always, whatever the chat's switch for its own traces says (chat ADR 0018). A reason that cannot be masked leaves as `[withheld: masking unavailable]`, the placeholder a text of the chat's traces leaves as then (chat ADR 0007), and the annotation is still sent.
- **Metadata**: the reviewer's user id and never a name, the review reasons the proposal waited with, the fields a correction changed with their proposed and final values (teams by name), the time awaiting review and the time since taking in seconds, the prompt version and the model alias.

Phoenix shows an annotation's metadata and cannot filter on it. The prompt version and the model alias are therefore also on every span of the triage's trace (triage ADR 0001), which Phoenix does filter on, and the copies in the metadata are for reading.

An approval is not proof of a good proposal. Under load people approve without reading. The time since taking exposes that: an approval seconds after the reviewer took the proposal was hardly read. Taking is optional, so that time is present only when the reviewer who decided had taken the proposal, and a hasty approval may skip taking altogether. The triage state records when a proposal was taken for this.

An annotation is sent only for a decision that changed the triage's state. An overridden proposal, and one discarded because the ticket's text changed (triage ADR 0005), send nothing, because nobody judged them. A repeated decision that changes nothing (ADR 0003) sends nothing. A proposal without a trace id, such as the demo data's, sends nothing. Proposals applied automatically get no annotation either: no person looked at them.

The annotation is sent after the decision's transaction commits and off the thread of the review. The review publishes an event inside its transaction, and a listener runs after the commit on an executor of its own, with a virtual thread per decision. This pairs with triage ADR 0002: a listener runs *before* the commit for state that must exist together with what the transaction writes, and *after* it for an effect outside the app, which must not happen for a decision that was rolled back.

Sending is best effort. Phoenix being down never fails or delays a review. The client waits 2 seconds to connect and 5 seconds for the answer, a failure is logged at warn without the dismissal's reason, and nothing is sent again. The request asks Phoenix to answer synchronously (`sync=true`), so a trace it does not know is a 404 and is logged at info: the app's traces were switched off when the ticket was analysed (chat ADR 0015), or Phoenix restarted and forgot them. Phoenix names the trace in that 404, and a 404 that does not name it is logged at warn: it comes from a `PHOENIX_URL` that does not lead to Phoenix's API, and every review would end there unnoticed. Asked without it, Phoenix answers 200 and drops the annotation silently when the trace never comes.

This records the signal. Scoring proposals against reviewers' decisions, and turning corrections into evaluation cases, stays with `lesson-5`.

## Considered Options

- **Leaving the decision in the database.** This was rejected because the acceptance rate per prompt version would need a report of the app's own, while Phoenix already holds the traces, the prompt versions and the models to group it by.
- **A graded score**, such as the share of fields left unchanged. This was rejected for the reason above.
- **Sending inside the review's transaction, or on its thread after the commit.** This was rejected because a slow Phoenix would hold a database lock or keep the reviewer waiting for seconds, for an effect they do not see.
- **An outbox or a retry queue.** This was rejected because the annotation is a measurement, not state. While Phoenix is down, its traces of the same minutes are lost too, so an annotation kept for later would have no trace to land on. Triage ADR 0003 rejected `@Async` for the analysis because a restart loses the work in flight; here that loss is accepted, and the decision itself is in the database.
- **Phoenix's default, asynchronous insert.** This was rejected because the app could not tell a recorded annotation from a dropped one.
- **Virtual threads for the whole app** (`spring.threads.virtual.enabled`). This was rejected because it changes how every request and scheduled task runs, for one call that waits.
- **The reviewer's name in the metadata.** This was rejected because Phoenix is outside the app's permissions, and the id is enough to group by.

## Consequences

- The app calls Phoenix's REST API besides sending spans over OTLP. Its address is `retrofit.phoenix.url` (`PHOENIX_URL`), required like the OTLP endpoint, so a backend other than Phoenix (chat ADR 0007) takes the spans but not the annotations.
- The client is not triage's. It lives in the package `app.retrofit.phoenix`, with its executor and the app's `@EnableAsync`, as `personaldata` holds the Presidio client (knowledge ADR 0009): a feature that annotates a trace uses it without importing another feature, and triage can be removed without it (triage ADR 0002). Its `Phoenix`, `TraceAnnotation` and `Answer` are public for that, and `StubPhoenix` is public in the tests' package of the same name.
- The call is made with a plain HTTP client, not one Spring observes: an observed call would be a trace of its own in the project it annotates.
- The executor is a bean that is no default candidate. Spring Boot configures its own task executor, which streams the chat's answers, only while no other executor is a default candidate.
- The app now runs `@Async` methods. Only the annotation's listener is one.
- A proposal taken before the taking time was recorded has none, so its decision carries no time since taking.
- The regular tests run against a stub of Phoenix that records what it receives, shared by every suite.
