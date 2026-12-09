package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.time.Duration;
import java.util.List;
import java.util.Map;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;

import tools.jackson.databind.JsonNode;

/// Triage's gauges as support staff read them in `/actuator/metrics` (triage ADR 0008): the review queue and its
/// oldest proposal, the triages not yet through their analysis and those of them being retried, the failed triages,
/// and the completed ones by triage outcome.
class TriageMetricsTests extends TriageServerContext {

	private static final String PROBLEMS = "https://retrofit.app/problems/";

	private static final String VALID = proposal("BUG", "HIGH", "Sign-in is down.", "[]", "[]");

	private static final String INVALID = proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]");

	@Test
	void theReviewQueuesSizeAndTheTimeAwaitingReviewOfItsOldestProposalFallToZeroOnceBothAreDecided() {
		var started = clock.instant();
		var older = raise("Cannot sign in", "Nobody can sign in.");
		analyse(VALID);
		clock.shift(Duration.ofHours(1));
		var newer = raise("Typo on the billing page", "The word invoice is misspelled.");
		analyse(VALID);

		assertThat(value("triage.queue.size")).isEqualTo(2);
		var oldestAge = metric("triage.queue.oldest.age");
		assertThat(oldestAge.get("baseUnit").asString()).isEqualTo("seconds");
		assertThat(value(oldestAge)).as("the older proposal has waited the hour and what the test took")
				.isBetween(3600.0, (double) Duration.between(started, clock.instant()).toSeconds());

		review(supportSession, older, "approve", Map.of("proposalId", proposalId(older)));
		review(supportSession, newer, "dismiss", Map.of("proposalId", proposalId(newer), "reason", "A duplicate."));

		assertThat(value("triage.queue.size")).isZero();
		assertThat(value("triage.queue.oldest.age")).isZero();
	}

	/// Another instance of the app stored the proposal, and this one's clock is a minute behind it.
	@Test
	void aProposalStoredAheadOfThisInstancesClockHasWaitedNoTimeNotANegativeOne() {
		raise("Cannot sign in", "Nobody can sign in.");
		analyse(VALID);
		clock.shift(Duration.ofMinutes(-1));

		assertThat(value("triage.queue.oldest.age")).isZero();
	}

	@Test
	void aTriageNotYetThroughItsAnalysisIsPendingAndIsRetriedOnceAnAnalysisWasDelayedOrUsedAnAttempt() {
		raise("Cannot sign in", "Nobody can sign in.");

		assertThat(value("triage.jobs.pending")).isEqualTo(1);
		assertThat(value("triage.jobs.retried")).isZero();

		masker.failing(true);
		worker.processDue();
		masker.failing(false);

		assertThat(value("triage.jobs.pending")).as("after a delay").isEqualTo(1);
		assertThat(value("triage.jobs.retried")).as("after a delay").isEqualTo(1);

		clock.shift(Duration.ofSeconds(31));
		model.script(answer(INVALID), answer(INVALID));
		worker.processDue();

		assertThat(value("triage.jobs.pending")).as("after a used attempt").isEqualTo(1);
		assertThat(value("triage.jobs.retried")).as("after a used attempt, which forgets the delay").isEqualTo(1);

		clock.shift(Duration.ofSeconds(31));
		analyse(VALID);

		assertThat(value("triage.jobs.pending")).as("with its proposal stored").isZero();
		assertThat(value("triage.jobs.retried")).as("with its proposal stored").isZero();
	}

	/// The ceiling is one row for the whole app, and the shared database keeps it after a test.
	@AfterEach
	void liftTheCeiling() {
		jdbc.sql("DELETE FROM triage_ceiling").update();
	}

	/// The sign that triage is stopped (triage ADR 0008 and 0009): the pending triages pile up, with no retry behind them.
	@Test
	void whileTriageIsStoppedANewTicketsTriageIsPendingAndNotRetriedAndTheModelIsNotCalled() {
		jdbc.sql("INSERT INTO triage_ceiling (mode, created_at, updated_at) VALUES ('STOPPED', now(), now())")
				.update();
		raise("Cannot sign in", "Nobody can sign in.");

		worker.processDue();

		assertThat(value("triage.jobs.pending")).isEqualTo(1);
		assertThat(value("triage.jobs.retried")).isZero();
		assertThat(model.prompts()).isEmpty();
	}

	@Test
	void aTriageThatUsedItsAttemptsIsFailedNotPendingAndARetryReturnsItToPendingWithNothingBehindIt() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(answer(INVALID), answer(INVALID), answer(INVALID), answer(INVALID), answer(INVALID),
				answer(INVALID));
		for (var attempt = 0; attempt < 3; attempt++) {
			worker.processDue();
			clock.shift(Duration.ofSeconds(31));
		}

		assertThat(value("triage.jobs.failed")).isEqualTo(1);
		assertThat(value("triage.jobs.pending")).isZero();

		var retry = review(supportSession, reference, "retry", Map.of());

		assertThat(retry.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(value("triage.jobs.failed")).isZero();
		assertThat(value("triage.jobs.pending")).isEqualTo(1);
		assertThat(value("triage.jobs.retried")).as("a retry by support staff starts with every attempt ahead").isZero();
	}

	@Test
	void theCompletedTriagesAreCountedByTriageOutcomeWithEveryOutcomeThereFromTheStart() {
		var outcomes = List.of("applied_automatically", "approved", "corrected", "dismissed", "overridden",
				"shadow");

		var tags = metric("triage.completed").get("availableTags");
		assertThat(tags).hasSize(1);
		assertThat(tags.get(0).get("tag").asString()).isEqualTo("outcome");
		assertThat(tags.get(0).get("values").valueStream().map(JsonNode::asString))
				.containsExactlyInAnyOrderElementsOf(outcomes);
		assertThat(outcomes).allSatisfy(outcome -> assertThat(completed(outcome)).as(outcome).isZero());

		var reference = raise("Cannot sign in", "Nobody can sign in.");
		analyse(VALID);
		var correction = review(supportSession, reference, "correct",
				Map.of("proposalId", proposalId(reference), "priority", "CRITICAL"));

		assertThat(correction.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(completed("corrected")).isEqualTo(1);
		assertThat(outcomes).filteredOn(outcome -> !outcome.equals("corrected"))
				.allSatisfy(outcome -> assertThat(completed(outcome)).as(outcome).isZero());
	}

	@Test
	void aTriageCompletedInShadowIsCountedUnderTheOutcomeShadow() {
		jdbc.sql("UPDATE triage_mode SET mode = 'SHADOW' WHERE organization_id = "
				+ "(SELECT organization_id FROM app_user WHERE id = :id)").param("id", customer.id()).update();
		raise("Cannot sign in", "Nobody can sign in.");

		analyse(VALID);

		assertThat(completed("shadow")).isEqualTo(1);
		assertThat(value("triage.queue.size")).as("a shadow proposal waits for nobody").isZero();
	}

	@Test
	void aCustomerIsRefusedTheMetricsAnAnonymousRequestIsUnauthenticatedAndHealthAnswersBoth() {
		for (var path : List.of("/actuator/metrics", "/actuator/metrics/triage.queue.size")) {
			var asCustomer = get(customerSession, path);
			var anonymous = get(null, path);

			assertThat(asCustomer.getStatusCode()).as(path).isEqualTo(HttpStatus.FORBIDDEN);
			assertThat(asCustomer.getBody().get("type").asString()).isEqualTo(PROBLEMS + "auth/forbidden");
			assertThat(anonymous.getStatusCode()).as(path).isEqualTo(HttpStatus.UNAUTHORIZED);
		}
		assertThat(get(supportSession, "/actuator/metrics").getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(get(customerSession, "/actuator/health").getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(get(null, "/actuator/health").getStatusCode()).isEqualTo(HttpStatus.OK);
	}

	private void analyse(String answer) {
		model.script(answer(answer));
		worker.processDue();
	}

	private String proposalId(String reference) {
		return triage(reference).get("proposal").get("id").asString();
	}

	/// `GET /actuator/metrics/{name}` as support staff; `name` may end in a `?tag=` selection.
	private JsonNode metric(String name) {
		var response = get(supportSession, "/actuator/metrics/" + name);
		assertThat(response.getStatusCode()).as(name).isEqualTo(HttpStatus.OK);
		return response.getBody();
	}

	private double completed(String outcome) {
		return value("triage.completed?tag=outcome:" + outcome);
	}

	private double value(String name) {
		return value(metric(name));
	}

	private static double value(JsonNode metric) {
		var measurements = metric.get("measurements");
		assertThat(measurements).hasSize(1);
		assertThat(measurements.get(0).get("statistic").asString()).isEqualTo("VALUE");
		return measurements.get(0).get("value").asDouble();
	}

	private ResponseEntity<JsonNode> get(@Nullable String session, String uri) {
		var request = http().get().uri(uri);
		if (session != null) {
			request = request.header(HttpHeaders.COOKIE, "SESSION=" + session);
		}
		return request.retrieve().toEntity(JsonNode.class);
	}

}
