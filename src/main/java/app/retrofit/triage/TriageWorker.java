package app.retrofit.triage;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.Optional;

import org.jspecify.annotations.Nullable;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Service;
import org.springframework.transaction.support.TransactionTemplate;

import app.retrofit.organization.Caller;
import app.retrofit.organization.CallerLookup;
import app.retrofit.triage.TriageAnalysis.Delayed;
import app.retrofit.triage.TriageAnalysis.Outcome;
import app.retrofit.triage.TriageAnalysis.Proposed;
import app.retrofit.triage.TriageAnalysis.Refused;
import app.retrofit.triage.TriageConfiguration.TriageProperties;
import app.retrofit.triage.TriageStates.Claim;
import io.micrometer.observation.Observation;
import io.micrometer.observation.ObservationRegistry;
import io.micrometer.tracing.Tracer;

/// Works through the triage states that are due (triage ADR 0003). It claims one state at a time under a lease, runs
/// the analysis outside any transaction, because a model call must not hold a database lock, and writes the result in
/// a transaction of its own. A clear-cut proposal is applied to its ticket in that transaction, as the triage account
/// (triage ADR 0005). A state it could not finish is due again later: at once after its lease when the app
/// stopped, after a growing delay when a service was down, and up to the attempt limit when the analysis was refused,
/// outlived its lease or left a result that could not be stored.
///
/// Every analysis is one trace (triage ADR 0001), whose id its proposal keeps.
@Service
class TriageWorker {

	private static final Logger log = LoggerFactory.getLogger(TriageWorker.class);

	private final TriageStates states;

	private final TriageAnalysis analysis;

	private final ProposalApplication application;

	private final TransactionTemplate transaction;

	private final CallerLookup callers;

	private final TriagePrompt prompt;

	private final TriageProperties properties;

	private final Clock clock;

	private final ObservationRegistry observations;

	private final Tracer tracer;

	/// What a state fails with when its last attempt was an analysis that outlived its lease.
	static final String OUTLIVED_ITS_LEASE = "The analysis did not finish within its lease";

	/// Whether the last run found no account to run as: the schedule comes back every few seconds, and says so once.
	private volatile boolean accountRefused;

	TriageWorker(TriageStates states, TriageAnalysis analysis, ProposalApplication application,
			TransactionTemplate transaction, CallerLookup callers, TriagePrompt prompt, TriageProperties properties,
			Clock clock, ObservationRegistry observations, Tracer tracer) {
		this.states = states;
		this.analysis = analysis;
		this.application = application;
		this.transaction = transaction;
		this.callers = callers;
		this.prompt = prompt;
		this.properties = properties;
		this.clock = clock;
		this.observations = observations;
		this.tracer = tracer;
	}

	/// Analyses every state that is due now, one after another. A state this run returns to pending analysis is due
	/// only after now, so the run handles each state once and ends. Each lease runs from its own claim: one from the
	/// start of the run would be half spent for the last states of a backlog.
	void processDue() {
		Caller account;
		try {
			account = callers.current(properties.accountId());
		}
		catch (CallerLookup.CallerRefused refused) {
			if (!accountRefused) {
				log.error("Triage is not running: its account {} is disabled or does not exist", refused.userId());
			}
			accountRefused = true;
			return;
		}
		// A customer sees no team and only their own tickets, so every analysis would fail, each ticket in its turn.
		if (!(account instanceof Caller.Support support)) {
			if (!accountRefused) {
				log.error("Triage is not running: its account {} is not support staff", account.id());
			}
			accountRefused = true;
			return;
		}
		accountRefused = false;
		var dueAt = clock.instant();
		for (var claim = claim(dueAt); claim.isPresent(); claim = claim(dueAt)) {
			process(support, claim.get());
		}
	}

	private Optional<Claim> claim(Instant dueAt) {
		// PostgreSQL keeps microseconds, and a claim is recognised by the end of its lease.
		var now = clock.instant().truncatedTo(ChronoUnit.MICROS);
		return states.claim(dueAt, now.plus(properties.lease()), now);
	}

	private void process(Caller.Support account, Claim claim) {
		if (settled(account, claim)) {
			return;
		}
		if (claim.attempts() >= properties.maxAttempts()) {
			log.warn("Attempt {} of {} to triage {} outlived its lease, so the triage failed", claim.attempts(),
					properties.maxAttempts(), claim.reference());
			states.fail(claim, OUTLIVED_ITS_LEASE, clock.instant());
			return;
		}
		var context = new TriageTracing.Analysis(claim.reference(), prompt.version(), properties.model());
		Observation.createNotStarted(TriageTracing.ANALYSIS, () -> context, observations)
				.contextualName("triage analysis")
				.observe(() -> {
					Outcome outcome;
					try {
						outcome = analysis.analyze(account, claim.reference());
					}
					catch (RuntimeException ex) {
						log.error("The triage of {} failed unexpectedly", claim.reference(), ex);
						outcome = new Refused("The analysis failed unexpectedly (" + ex.getClass().getName() + ")");
					}
					var written = outcome;
					var held = Observation.createNotStarted(TriageTracing.WRITE, observations)
							.contextualName("triage write")
							.observe(() -> stored(account, claim, written));
					if (!held) {
						log.warn("The triage of {} outlived its lease, so its result was dropped", claim.reference());
					}
				});
	}

	/// Whether the claim was settled without an analysis, by the proposal the ticket already has for its text. A
	/// settle that fails uses an attempt like a result that could not be stored: thrown out of the loop, it would
	/// stop the triage of every other due ticket and come back first after each lease.
	private boolean settled(Caller.Support account, Claim claim) {
		try {
			var proposed = transaction.execute(_ -> application.settleProposed(account, claim, clock.instant()));
			if (Boolean.TRUE.equals(proposed)) {
				log.warn("The triage of {} has a proposal for its current text, so it was not analysed again",
						claim.reference());
				return true;
			}
			return false;
		}
		catch (RuntimeException ex) {
			log.error("The proposal of {} for its current text could not be settled", claim.reference(), ex);
			write(account, claim,
					new Refused("The stored proposal could not be settled (" + ex.getClass().getName() + ")"));
			return true;
		}
	}

	/// Writes the outcome. A proposal the database refuses, such as one for a team deleted during the analysis,
	/// uses an attempt like an analysis that was refused: left under its lease, the state would hide why it came back.
	private boolean stored(Caller.Support account, Claim claim, Outcome outcome) {
		try {
			return write(account, claim, outcome);
		}
		catch (RuntimeException ex) {
			log.error("The result of the triage of {} could not be stored", claim.reference(), ex);
			return write(account, claim,
					new Refused("The result could not be stored (" + ex.getClass().getName() + ")"));
		}
	}

	private boolean write(Caller.Support account, Claim claim, Outcome outcome) {
		var now = clock.instant();
		return switch (outcome) {
			case Proposed(var proposal) -> {
				var traceId = traceId();
				yield Boolean.TRUE.equals(
						transaction.execute(_ -> application.propose(account, claim, proposal, traceId, now)));
			}
			case Delayed(var reason) -> {
				log.warn("The triage of {} is delayed: {}", claim.reference(), reason);
				yield states.delay(claim, reason, now.plus(backoff(claim.delays())), now);
			}
			case Refused(var reason) -> {
				var last = claim.attempts() + 1 >= properties.maxAttempts();
				log.warn("Attempt {} of {} to triage {} ended without a proposal: {}", claim.attempts() + 1,
						properties.maxAttempts(), claim.reference(), reason);
				yield states.useAttempt(claim, reason, last ? null : now.plus(backoff(0)), now);
			}
		};
	}

	/// The initial delay doubled for every delay the state already had, up to the maximum.
	private Duration backoff(int delays) {
		var backoff = properties.backoff();
		var delay = backoff.initial().multipliedBy(1L << Math.min(delays, 20));
		return delay.compareTo(backoff.max()) > 0 ? backoff.max() : delay;
	}

	private @Nullable String traceId() {
		var span = tracer.currentSpan();
		return span == null ? null : span.context().traceId();
	}

}
