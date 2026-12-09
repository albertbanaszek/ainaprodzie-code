package app.retrofit.triage;

import java.time.Clock;
import java.time.Duration;
import java.util.Locale;

import org.springframework.stereotype.Component;

import io.micrometer.core.instrument.Gauge;
import io.micrometer.core.instrument.MeterRegistry;
import io.micrometer.core.instrument.binder.MeterBinder;

/// Triage's gauges in `/actuator/metrics` (triage ADR 0008). Each one runs its query when it is read, so it is right
/// after a restart and on every instance; nothing is counted in memory.
///
/// It reads [TriageStates] without a caller, past [TriageQueries]: a gauge has no caller to check, and it gives
/// numbers, never a ticket. Who may read the endpoint is `SecurityConfig`'s rule for `/actuator/**`.
@Component
class TriageMetrics implements MeterBinder {

	private final TriageStates states;

	private final Clock clock;

	TriageMetrics(TriageStates states, Clock clock) {
		this.states = states;
		this.clock = clock;
	}

	@Override
	public void bindTo(MeterRegistry registry) {
		Gauge.builder("triage.queue.size", () -> states.counts().awaitingReview())
				.description("Proposals awaiting review: the review queue")
				.register(registry);
		Gauge.builder("triage.queue.oldest.age", this::oldestTimeAwaitingReview)
				.description("Time awaiting review of the proposal that has waited longest; 0 while the queue is empty")
				.baseUnit("seconds")
				.register(registry);
		Gauge.builder("triage.jobs.pending", () -> states.unanalyzed().total())
				.description("Triages not yet through their analysis: pending analysis or analyzing")
				.register(registry);
		Gauge.builder("triage.jobs.retried", () -> states.unanalyzed().retried())
				.description("Triages not yet through their analysis with an attempt or a delay behind them")
				.register(registry);
		Gauge.builder("triage.jobs.failed", () -> states.counts().failed())
				.description("Failed triages, which wait for a retry")
				.register(registry);
		for (var outcome : TriageOutcome.values()) {
			Gauge.builder("triage.completed", () -> states.completed(outcome))
					.description("Completed triages of each triage outcome")
					.tag("outcome", outcome.name().toLowerCase(Locale.ROOT))
					.register(registry);
		}
	}

	private long oldestTimeAwaitingReview() {
		return states.oldestAwaitingReview()
				.map(since -> Math.max(0L, Duration.between(since, clock.instant()).toSeconds()))
				.orElse(0L);
	}

}
