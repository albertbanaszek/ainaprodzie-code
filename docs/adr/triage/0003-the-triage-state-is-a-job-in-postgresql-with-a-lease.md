# The triage state is a job in PostgreSQL, with a lease

The requirements ask for background job processing in one application with one database, and the agenda for resuming after a restart. The ticket's triage state is itself the job, in a table of triage's own:

- the state (pending analysis, analyzing, awaiting review, completed, failed);
- the time the lease runs out;
- the number of attempts;
- the time of the next attempt;
- the reason of the last failure.

A scheduled worker claims due states with a row lock that skips locked rows, so two instances of the app never analyse the same ticket. It sets the state to analyzing with a lease, commits, and runs the analysis outside the transaction, because a model call must not hold a database lock. It writes the result in a new transaction.

Resuming after a restart is the lease. When the app stops mid-analysis, nobody writes the result, the lease runs out, and the state is due again on the next tick of any instance. The analysis that outlived its lease counts as an attempt: a restart costs a ticket one of its three, and a ticket whose analysis never ends, because it stops the app or runs past the lease every time, is failed after three instead of being analysed, and paid for, for ever.

There are two kinds of failure:

- **Transient**: the masking service or LiteLLM cannot be reached, a timeout, a rate limit. The state returns to pending analysis with a growing backoff and uses no attempt, so a provider's ten bad minutes do not fail every ticket raised during them.
- **Invalid answer**: still invalid after its repair (triage ADR 0004). It uses an attempt. After three the state is failed with its reason, and support staff may retry it, which returns it to pending analysis with fresh attempts and without that reason. A triage whose proposal was made for a text the ticket no longer has returns the same way (triage ADR 0005).

Any other failure that waiting does not cure counts like an invalid answer: a request LiteLLM refuses for what it holds (400, 413 or 422, such as its guardrail's 400 for a card number), an error in the analysis itself, or a proposal the database refuses, such as one for a team deleted during the analysis. The worker goes on with the next state after any of them. Every other answer of LiteLLM is transient, a refused key included: it is about the service, not about this ticket, and every ticket raised meanwhile would meet it. The next attempt waits for the initial backoff too, so one run of the worker handles each state once.

A ticket is analysed once per text. A proposal records the title and description it was made for. When a claim finds that the ticket's latest proposal was made for the text the ticket holds now, the worker settles the triage without calling the model, and the triage becomes what that proposal's own fate makes it: completed as shadow for a shadow proposal (triage ADR 0009), completed with the outcome of the decision for a decided one, completed as applied automatically for an automatic one without a review reason whose values the ticket holds, and awaiting review with that proposal otherwise. Nothing settled returns to the review queue. The check runs with the ticket's row locked, before the analysis, whatever brought the state back to pending analysis, so a defect that returns a settled triage for analysis costs a log line and no model call. A settle that fails counts like a proposal the database refuses: it uses an attempt, and the worker goes on with the next state.

Only the latest proposal counts. A text that returns to one an older proposal was made for, after a newer proposal for another text, is analysed: settling it with the older proposal would show the reviewer the newer one and send the ticket round again. A new text, a retry of a failed triage and an analysis discarded while stopped (triage ADR 0009) have no latest proposal for the text, so each is analysed.

The worker has one public operation that processes what is due. The schedule calls it, and the tests call it directly with the shiftable test clock, so leases, backoff and attempts are tested without waiting.

## Considered Options

- **A job library** such as JobRunr or db-scheduler. This was rejected because a dependency is added only when the platform cannot do the job (development conventions). A table and `FOR UPDATE SKIP LOCKED` can, and the lease, which is what the lesson teaches, would disappear into the library.
- **`@Async` or an in-memory queue.** This was rejected because a restart loses the work in flight, which is the case the agenda names.
- **A message broker.** This was rejected because the requirements allow one application and one database.
- **Every failure as an attempt.** This was rejected because of the provider outage above.
- **An expired lease that uses no attempt.** This was rejected because nothing then bounds a ticket whose analysis never writes a result: it is claimed again every lease, each time for the price of an analysis.
- **A budget in LiteLLM as the limit on a runaway analysis**, per model on the app's key (`model_max_budget`) or on a virtual key of triage's own. This was rejected because LiteLLM 1.108.8 answers "You must have an enterprise license to set model_max_budget", and a key of triage's own needs a second model client. The app key's daily budget stays the last limit; the invariant above is what stops one ticket from spending it.

## Consequences

- The lease has to outlast the longest analysis, the model's timeout and the repair included. Otherwise a slow analysis is claimed a second time while the first still runs. The second write then finds the state no longer analyzing under its lease and is dropped.
- Backoff and the attempt limit are configuration, not code.
- The end of the lease also names the claim. A result is written only while the state is still analyzing under the lease it was claimed with, so no separate token is stored.
