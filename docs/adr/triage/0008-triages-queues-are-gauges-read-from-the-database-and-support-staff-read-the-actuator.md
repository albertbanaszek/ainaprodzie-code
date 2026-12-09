# Triage's queues are gauges read from the database, and support staff read the actuator

Triage has two queues: the triages waiting for their analysis and the proposals awaiting review. Six gauges in `/actuator/metrics` say how both are doing, so nobody has to open the review queue to learn that proposals pile up, that the oldest has waited for days, that analyses fail and are retried, or that the worker has stopped.

| Metric | Reads |
|---|---|
| `triage.queue.size` | The proposals awaiting review: the review queue, the number the navigation shows. |
| `triage.queue.oldest.age` | The time awaiting review of the proposal that has waited longest, in whole seconds on the app's clock; 0 while the queue is empty, and never below 0 when another instance's clock stored the proposal ahead of this one's. |
| `triage.jobs.pending` | The triages not yet through their analysis: pending analysis or analyzing. |
| `triage.jobs.retried` | Those of `triage.jobs.pending` with an attempt or a delay behind them. |
| `triage.jobs.failed` | The failed triages, which wait for a retry by support staff. |
| `triage.completed`, tag `outcome` | The completed triages of each triage outcome: `applied_automatically`, `approved`, `corrected`, `dismissed`, `overridden`, `shadow`. All six exist from the start and read 0 before the first one. |

Each gauge runs its query when it is read. Nothing is counted in memory, so a gauge is right after a restart and on two instances. There is no cache either: the app's one meter registry is the in-memory one behind the endpoint, and it calls a gauge only when somebody reads it. The events are counted already, because every analysis is an observation: the timers `retrofit.triage.analysis`, `.masking`, `.retrieval`, `.validation` and `.write` hold how many ran and how long they took.

`triage.jobs.retried` is how many triages are being retried now, not how many retries there were. It rises during a provider's outage, because a delay uses no attempt (triage ADR 0003) and nothing limits how many a triage has, and when answers stay invalid, and it falls to 0 once the analyses pass. It is one number, with no tag that tells a delay from a used attempt. A triage that support staff retry starts with every attempt ahead of it, so it is pending and not retried.

`triage.queue.size` counts the review queue alone. The triages waiting for their analysis have `triage.jobs.pending`, which grows whenever nothing is analysed: while the triage account is disabled the log says so once, and while a mode or the ceiling is stopped (triage ADR 0009) the claim skips the states of the organizations it stops. In both, every new ticket stays pending analysis. The gauge alone does not say which of the two it is.

The share of corrections is `corrected / (approved + corrected)`, read from `triage.completed`, which also gives the share applied automatically. Phoenix's `review` annotation (triage ADR 0007) covers only the decisions that have a trace, and forgets them with its data.

The gauges read the triage states without a caller, past the read side that says who reads triage. A gauge has no caller to check, and it returns numbers, never a ticket. Who reads them is decided for the whole endpoint: `/actuator/**` needs the support role, a customer is answered 403, and `/actuator/health` with its probes stays public. With `metrics` exposed the endpoint serves every meter of the app, the JVM's, the connection pool's, the sessions' and the model's token usage included. The rule before this one let any signed-in user in, so a customer would read them all. The rule is the one `/api/teams` has, and it covers whatever endpoint is exposed later. The check that a signed-in account is still enabled runs on `/actuator/**` as it does on `/api/**`, so a support account disabled since it signed in reads no metrics.

The gauges are named as the course's agenda names them, `triage.*`. The timers keep `retrofit.triage.*`: they are named after the observations, which the trace filter selects triage's spans by.

## Considered Options

- **Counters in memory**, raised as proposals are stored and decided. This was rejected because a restart sets them to 0 and each instance counts its own share, while the queues are in the database.
- **One queue gauge with a tag** for the review queue and for the triages waiting for analysis. This was rejected because the endpoint, read without the tag, adds the two queues together.
- **An age for the oldest pending analysis.** This was rejected because the triage state's creation time is the ticket's, and is wrong once a retry or a changed text returns the triage to pending analysis. A column for it is a change of its own.
- **Phoenix's annotation alone for the share of corrections.** This was rejected for the reason above: it holds only the decisions with a trace, for as long as Phoenix keeps its data.
- **A management port** for the actuator. This was rejected because it moves `health` too, which the deployment's healthcheck, `scripts/redteam` and Vite's proxy read on the app's port.
- **Any signed-in user reads the actuator**, the rule until now. This was rejected because a customer would read every meter of the app.
- **New names for the timers**, under `triage.*` like the gauges. This was rejected because renaming the observations changes the trace filter and its tests, for a name only.

## Consequences

- Every read of a gauge is a query, and `triage.completed` read without a tag runs six, each on its own: a decision committed between two of them makes their sum differ by one from the table at any single moment. Counting the completed triages scans the table, which the demo's size does not notice.
- Nothing watches the gauges: there is no metrics backend and no alert, so somebody has to read the endpoint.
- The actuator is closed to customers whatever it exposes next, and an endpoint a customer should read needs a rule of its own.
