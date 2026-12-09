# A triage mode per organization decides how far triage reaches, and one ceiling caps them all

On `lesson-4` triage works for every organization or for none: the worker claims every due state and applies every clear-cut proposal (triage ADR 0005). Nothing in the running app changes that. The worker stops only while its account is disabled (triage ADR 0008), which no screen of the app does. A customer cannot be brought in carefully, and one whose proposals got worse cannot be taken out.

Each organization has a triage mode, one of four values in this order:

| Mode | The worker | A proposal |
|---|---|---|
| stopped | Analyses nothing. A new ticket still gets its triage state, pending analysis (triage ADR 0002). | None is made. |
| shadow | Analyses. | Is stored and applies nothing. It never enters the review queue (triage ADR 0010). |
| review | Analyses. | Waits for a person, a clear-cut one too. |
| automatic | Analyses. | As on `lesson-4`: one without a review reason is applied, one with a review reason waits. |

An organization with no stored mode is in shadow, so a new customer is never automated by default. Rolling out is moving an organization one step up and rolling back one step down.

A ceiling is one more value of the same four for the whole app, automatic by default. The mode that applies to an organization, its applying mode, is the lower of its own mode and the ceiling. The ceiling never changes a stored mode: a ceiling of stopped stops triage for every organization with one change, a ceiling of review takes automation back everywhere, and lifting it returns each organization to its own mode.

**Stored, changed and recorded.** The modes, the ceiling and the history of their changes are in triage's own tables and endpoints (triage ADR 0002), and support staff read and change them on a page of its own in `features/triage`, beside the review queue. The Settings page is the chat's (chat ADR 0001), and a control for triage on it would conflict on every merge forward. Any support staff member changes a mode or the ceiling, and the change applies from the next read, without a restart, because both are read from the database where they decide. The last write wins, as with the chat's settings (chat ADRs 0018 to 0020) and a link's type (ADR 0003). Every change adds a row to one history: who, when, the value before and the value after. A change of the ceiling is a row of the same history, and names no organization. The ceiling is stored as one row at most, and no row means automatic. Setting a value the setting already has changes nothing and adds no row.

**Where the mode decides.** In two places, each with its own reason.

- **The worker's claim.** It claims only the states whose ticket's organization has an applying mode above stopped, so the model is not called for a stopped organization. A mode checked only after the analysis would pay for every analysis it then discards. A ticket raised while stopped keeps its triage state, pending analysis, and is analysed once the mode is raised. So does a state whose analysis outlived its lease: it waits for the mode to rise, and the claim then counts that lease as an attempt, as it does for any state.
- **The transaction that stores the proposal**, the one that locks the ticket's row and decides "clear-cut" (triage ADR 0005). An analysis takes seconds, up to the lease (triage ADR 0003), and a person may change the mode meanwhile as they may change the ticket. The mode that applies when the result lands decides what the result does, not the one the claim read:

| Applying mode when the proposal is stored | Result |
|---|---|
| stopped | The analysis is discarded: no proposal is stored, and the triage returns to pending analysis without using an attempt (triage ADR 0003). |
| shadow | The proposal is stored and the triage is completed with the outcome shadow. Nothing is applied and nothing waits for review. |
| review | The proposal is stored and waits for a person, with the review reasons it has, which may be none. |
| automatic | As triage ADR 0005: a proposal without a review reason is applied, one with a review reason waits. |

The check of the ticket's fields (triage ADR 0005) guards a write of values, so it runs for a proposal applied at once, in automatic mode, and at a reviewer's decision. A shadow proposal writes nothing and a proposal that waits is checked when it is decided.

**A change of mode never touches an existing proposal.** A proposal records the mode it was made in, which is the applying mode when it was stored. The migration gives every earlier proposal automatic, the one behaviour `lesson-4` has. A shadow proposal does not enter the review queue when its organization moves up, an applied proposal stays applied when it moves down, and a proposal that waits keeps waiting and is decided by a person in any mode, stopped included. Stopping reaches what triage does, not what people do with it. A retry of a failed triage is a person's act on the triage state, so it is accepted while stopped and waits as pending analysis.

**An analysis that finishes while the applying mode is stopped is discarded.** Its triage is analysed again once the mode is raised, with the prompt and the ticket of that day. This costs the call that was in flight, which is all a stop wastes: the worker handles one state at a time on each instance. The discarded triage is due again at once and keeps the attempts it had, and no delay is set: the claim skips the states of a stopped organization, so nothing loops while the mode stays stopped, and the first run after it rises analyses the ticket.

**Review mode adds no review reason.** A clear-cut proposal in review mode waits with an empty list of review reasons, and the queue says why it waits, so a reviewer does not look for a doubt that is not there. This departs from the first sentence of triage ADR 0005, which now holds for automatic mode. A review reason says what about the ticket needs a person. A mode is a policy about the organization, and as a reason it would sit on every proposal of review mode. The number that justifies automatic is how many proposals without a review reason a reviewer approved unchanged, and it could no longer be read. The review reasons are computed and stored in every mode, shadow included, as before, the assignee's reason read when the proposal is stored.

**A person moves the mode, and the app enforces no threshold.** The app shows numbers beside the control that changes the mode, per organization and per prompt version, each proposal counted under the mode it was made in, not under the one its organization has today:

- shadow: how often the proposals agreed with what a person decided (triage ADR 0010);
- review: the decided proposals by outcome, the share of corrections as `corrected / (approved + corrected)`, and how many proposals without a review reason a reviewer approved unchanged;
- automatic: the proposals applied automatically and how many were overridden.

They are read from triage's tables, so they cover every decision, where Phoenix's annotation covers those with a trace and forgets them with its data (triage ADRs 0007 and 0008). Triage ADR 0006 leaves open what share of wrong applications is acceptable and whether production meets it. The people who know the customer answer that, and the app never moves a mode on its own.

A completed triage gets a sixth outcome, shadow, which triage ADR 0005 lists, and `triage.completed` (triage ADR 0008) gets the tag value `shadow`.

## Considered Options

- **Four separate mechanisms**: a switch, a shadow flag, a share of tickets and a rollback. This was rejected because they combine into states nobody means, such as a flag on a switch that is off, while the four values of one ladder are the only states there are. Rolling out and rolling back become one operation in two directions.
- **A share of tickets as the unit of rollout.** This was rejected because the people who decide know customers, not tickets. A share splits one customer's tickets between two behaviours, and the numbers of an organization would mix two modes.
- **One switch shared with the chat (chat ADR 0022).** This was rejected because the chat's switch is global, has two values and lives in the chat's table, page and endpoint, so triage would read another module's setting (triage ADR 0002, chat ADR 0001) or the chat would learn about triage. One incident would silence both. The chat's switch keeps stopping the chat alone, and triage is stopped by its own mode and ceiling.
- **A column on the organization.** This was rejected because the organization package is one triage depends on and not the other way round (triage ADR 0002).
- **A property or an environment variable.** This was rejected because it needs a restart, and the brake has to work during an incident.
- **A fifth review reason, "review mode".** This was rejected for the reason above.
- **Storing a proposal that finished while stopped.** This was rejected because "stopped" has to mean that nothing new appears: a stored proposal would be made after the stop, by a prompt and a ticket text the next analysis may replace, and nothing would read it.
- **Thresholds the app enforces**, such as an agreement a mode needs before it may be raised, or a mode that moves itself. This was rejected because the acceptable share depends on the customer and on what a miss costs, which a number in the app cannot hold, and a mode that moves without a person defeats the brake.

## Consequences

- An organization nobody has set analyses its tickets, at the app's cost, from its first ticket, and no person reads a proposal until it is compared (triage ADR 0010). Nothing of it is applied until a person moves the organization up.
- An upgrade from `lesson-4` stores no mode, so every organization that exists is in shadow from the first start and its clear-cut proposals stop being applied until support staff set its mode on the Triage modes page. The migration gives automatic to the earlier proposals, not to their organizations: a mode is a person's decision, and only the dev changeset stores one, for the three demo organizations.
- While triage is stopped, `triage.jobs.pending` (triage ADR 0008) grows with every ticket raised and falls once the mode is raised: it is the sign that triage is stopped, not that the worker is.
- The dev changeset sets Acme Corp to automatic, Globex to review and Initech to shadow, so the ladder is on the demo data, which only grows (`BRANCHES.md`). `TriageEval` sets automatic for its organizations itself.
- A prompt or a model that got worse is rolled back by a revert released through the gate (chat ADR 0025). The mode is the immediate brake, and a revert takes a release.
