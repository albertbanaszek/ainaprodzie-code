package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static app.retrofit.chat.ScriptedChatModel.failure;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.net.SocketTimeoutException;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;

import org.junit.jupiter.api.Test;

import com.openai.core.http.Headers;
import com.openai.errors.BadRequestException;
import com.openai.errors.InternalServerException;
import com.openai.errors.OpenAIIoException;
import com.openai.errors.RateLimitException;
import com.openai.errors.UnauthorizedException;
import com.openai.models.ErrorObject;

import app.retrofit.TestOrganizations;
import app.retrofit.chat.ScriptedChatModel.Step;

/// The triage state as a job (triage ADR 0003): leases, the two kinds of failure, backoff and attempts, with the
/// worker driven by the test and time moved on the test clock.
class TriageJobTests extends TriageServerContext {

	private static final String VALID = proposal("BUG", "HIGH", "Sign-in is down.", "[]", "[]");

	private static final String INVALID = proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]");

	@Test
	void threeAnalysesWhoseAnswerStaysInvalidAfterItsRepairFailTheTriageWithTheReason() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(answer(INVALID), answer(INVALID), answer(INVALID), answer(INVALID), answer(INVALID),
				answer(INVALID), answer(VALID));

		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		worker.processDue();
		assertThat(model.prompts()).as("the next attempt waits for its time").hasSize(2);
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("FAILED");
		assertThat(triage.get("failureReason").asString()).isEqualTo("The answer was still invalid after its repair. "
				+ "The sourceIds must be a list of ids given in the request: prioritization-rules, escalation-rules.");
		assertThat(triage.get("proposal").isNull()).isTrue();
		clock.shift(Duration.ofDays(1));
		worker.processDue();
		assertThat(model.prompts()).as("a failed triage is not analysed again").hasSize(6);
	}

	@Test
	void aMaskingOutageDelaysTheTriageLongerEachTimeAndUsesNoAttempt() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(answer(VALID));
		masker.failing(true);

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(triage.get("failureReason").asString()).isEqualTo("Presidio could not be read");
		for (var delay : List.of(30, 60, 120, 240)) {
			clock.shift(Duration.ofSeconds(delay - 1));
			masker.failing(false);
			worker.processDue();
			assertThat(model.prompts()).as("not due %s seconds after the failure", delay - 1).isEmpty();
			clock.shift(Duration.ofSeconds(2));
			masker.failing(true);
			worker.processDue();
		}
		assertThat(triage(reference).get("state").asString()).as("five outages are more than the three attempts")
				.isEqualTo("PENDING_ANALYSIS");
		masker.failing(false);
		clock.shift(Duration.ofSeconds(481));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage(reference).get("failureReason").isNull()).isTrue();
	}

	@Test
	void aSearchOrModelOutageARateLimitARefusedKeyAndATimeoutDelayTheTriageWithoutUsingAnAttempt() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		var outages = List.<Step>of(
				failure(InternalServerException.builder().statusCode(503).headers(Headers.builder().build())
						.error(error("The provider is down")).build()),
				failure(RateLimitException.builder().headers(Headers.builder().build())
						.error(error("Rate limit reached for: Nobody can sign in.")).build()),
				failure(UnauthorizedException.builder().headers(Headers.builder().build())
						.error(error("The provider refused the key")).build()),
				failure(new OpenAIIoException("Request failed", new SocketTimeoutException("timeout"))));
		var reasons = new ArrayList<String>();
		knowledge.unavailable(true);
		worker.processDue();
		reasons.add(triage(reference).get("failureReason").asString());
		knowledge.unavailable(false);
		for (var outage : outages) {
			clock.shift(Duration.ofMinutes(10));
			model.script(outage);
			worker.processDue();
			assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
			reasons.add(triage(reference).get("failureReason").asString());
		}

		assertThat(reasons).containsExactly("LiteLLM answered 500 (com.openai.errors.InternalServerException)",
				"LiteLLM answered 503 (com.openai.errors.InternalServerException)",
				"LiteLLM answered 429 (com.openai.errors.RateLimitException)",
				"LiteLLM answered 401 (com.openai.errors.UnauthorizedException)",
				"The model call failed (com.openai.errors.OpenAIIoException)");
		clock.shift(Duration.ofMinutes(10));
		model.script(answer(INVALID), answer(INVALID));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).as("the first attempt used, after five delays")
				.isEqualTo("PENDING_ANALYSIS");
		clock.shift(Duration.ofMinutes(10));
		model.script(answer(VALID));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	/// LiteLLM's guardrail blocks a request holding a card number with a 400, and would block it again a minute later.
	@Test
	void aRequestLiteLlmRefusesUsesAnAttempt() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		var refused = failure(BadRequestException.builder().headers(Headers.builder().build())
				.error(error("Blocked entity detected: CREDIT_CARD")).build());
		model.script(refused, refused, refused);

		for (var attempt = 0; attempt < 3; attempt++) {
			worker.processDue();
			clock.shift(Duration.ofSeconds(31));
		}

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("FAILED");
		assertThat(triage.get("failureReason").asString())
				.isEqualTo("LiteLLM answered 400 (com.openai.errors.BadRequestException)");
	}

	@Test
	void anAnalysisTheAppStoppedInIsPickedUpAgainOnceItsLeaseRanOut() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(() -> {
			throw new AppStopped();
		}, answer(VALID));

		assertThatThrownBy(worker::processDue).isInstanceOf(AppStopped.class);

		assertThat(triage(reference).get("state").asString()).isEqualTo("ANALYZING");
		clock.shift(properties.lease().minusSeconds(1));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).as("still under its lease").isEqualTo("ANALYZING");
		clock.shift(Duration.ofSeconds(2));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void anAnalysisThatOutlivesItsLeaseUsesAnAttemptAndTheThirdFailsTheTriage() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		Step stopped = () -> {
			throw new AppStopped();
		};
		model.script(stopped, stopped, stopped, answer(VALID));

		for (var attempt = 0; attempt < 3; attempt++) {
			assertThatThrownBy(worker::processDue).isInstanceOf(AppStopped.class);
			clock.shift(properties.lease().plusSeconds(1));
		}
		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("FAILED");
		assertThat(triage.get("failureReason").asString()).isEqualTo("The analysis did not finish within its lease");
		assertThat(model.prompts()).as("no fourth analysis").hasSize(3);
	}

	/// A team deleted during the analysis: the answer was valid when it came, and the proposal no longer is.
	@Test
	void aProposalTheDatabaseRefusesUsesAnAttemptAndTheRunGoesOnWithTheNextTicket() {
		var references = List.of(raise("Cannot sign in", "Nobody can sign in."),
				raise("Cannot sign in either", "Nobody can sign in."));
		var deletedTeamId = new TestOrganizations(jdbc).createTeam("Deleted-");
		var deletedTeam = jdbc.sql("SELECT name FROM team WHERE id = :id").param("id", deletedTeamId)
				.query(String.class).single();
		model.script(after(() -> jdbc.sql("DELETE FROM team WHERE id = :id").param("id", deletedTeamId).update(),
				answer(VALID.replace(TEAM, deletedTeam))), answer(VALID));

		worker.processDue();

		var triages = references.stream().map(this::triage).toList();
		assertThat(triages).extracting(triage -> triage.get("state").asString())
				.containsExactlyInAnyOrder("PENDING_ANALYSIS", "AWAITING_REVIEW");
		assertThat(triages).filteredOn(triage -> triage.get("state").asString().equals("PENDING_ANALYSIS"))
				.extracting(triage -> triage.get("failureReason").asString())
				.containsExactly("The result could not be stored "
						+ "(org.springframework.dao.DataIntegrityViolationException)");
		assertThat(jdbc.sql("SELECT attempts FROM triage_state WHERE state = 'PENDING_ANALYSIS'").query(Integer.class)
				.single()).isOne();
	}

	@Test
	void aResultThatComesAfterItsLeaseRanOutAndAnotherWorkerTookTheStateIsDropped() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(after(() -> {
			clock.shift(properties.lease().plusSeconds(1));
			worker.processDue();
		}, answer(proposal("BUG", "LOW", "The slow worker's answer.", "[]", "[]"))),
				answer(proposal("BUG", "HIGH", "The second worker's answer.", "[]", "[]")));

		worker.processDue();

		assertThat(model.prompts()).hasSize(2);
		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("proposal").get("rationale").asString()).isEqualTo("The second worker's answer.");
		assertThat(jdbc.sql("SELECT count(*) FROM triage_proposal").query(Long.class).single()).isOne();
	}

	/// A backlog: the first analysis takes nearly a whole lease, and the second ticket's lease must not have run with it.
	@Test
	void eachLeaseRunsFromItsOwnClaimNotFromTheStartOfTheRun() {
		raise("Cannot sign in", "Nobody can sign in.");
		raise("Cannot sign in either", "Nobody can sign in.");
		model.script(after(() -> clock.shift(properties.lease().minusSeconds(1)), answer(VALID)), after(() -> {
			clock.shift(Duration.ofSeconds(2));
			worker.processDue();
		}, answer(VALID)), answer(VALID));

		worker.processDue();

		assertThat(model.prompts()).as("no other worker could claim the second ticket meanwhile").hasSize(2);
	}

	@Test
	void twoWorkersAtOnceAnalyseEveryDueTicketExactlyOnce() throws Exception {
		var references = new ArrayList<String>();
		var answers = new ArrayList<Step>();
		for (var index = 0; index < 8; index++) {
			references.add(raise("Cannot sign in " + index, "Nobody can sign in."));
			answers.add(answer(VALID));
		}
		model.script(answers.toArray(Step[]::new));
		var start = new CountDownLatch(1);

		try (var workers = Executors.newFixedThreadPool(2)) {
			for (var index = 0; index < 2; index++) {
				workers.submit(() -> {
					start.await();
					worker.processDue();
					return null;
				});
			}
			start.countDown();
			workers.shutdown();
			assertThat(workers.awaitTermination(30, TimeUnit.SECONDS)).isTrue();
		}

		assertThat(model.prompts()).hasSize(8);
		assertThat(references).allSatisfy(reference -> assertThat(triage(reference).get("state").asString())
				.isEqualTo("AWAITING_REVIEW"));
		assertThat(jdbc.sql("SELECT count(*) FROM triage_proposal").query(Long.class).single()).isEqualTo(8);
	}

	@Test
	void whileTheTriageAccountIsDisabledNothingIsAnalysed() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(answer(VALID));
		users.disable(properties.accountId());

		worker.processDue();

		assertThat(model.prompts()).isEmpty();
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		users.enable(properties.accountId());
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void whileTheTriageAccountIsACustomerNothingIsAnalysed() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		model.script(answer(VALID));
		jdbc.sql("""
				UPDATE app_user
				SET roles = ARRAY['USER']::text[], team_id = NULL,
				    organization_id = (SELECT organization_id FROM app_user WHERE id = :customerId)
				WHERE id = :id
				""").param("customerId", customer.id()).param("id", properties.accountId()).update();
		try {
			worker.processDue();

			assertThat(model.prompts()).isEmpty();
			assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		}
		finally {
			jdbc.sql("""
					UPDATE app_user SET roles = ARRAY['SUPPORT']::text[], team_id = :teamId, organization_id = NULL
					WHERE id = :id
					""").param("teamId", teamId).param("id", properties.accountId()).update();
		}
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	private static ErrorObject error(String message) {
		return ErrorObject.builder().message(message).type("error").code("code").param("param").build();
	}

	/// What reaches no `catch` of the worker, as when the JVM stops in the middle of an analysis.
	private static final class AppStopped extends Error {

		private static final long serialVersionUID = 1L;

	}

}
