package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;
import static org.awaitility.Awaitility.await;

import java.time.Duration;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.stream.Stream;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.extension.ExtendWith;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.system.CapturedOutput;
import org.springframework.boot.test.system.OutputCaptureExtension;
import org.springframework.context.ApplicationContext;
import org.springframework.http.HttpStatus;

import app.retrofit.TestOrganizations;
import app.retrofit.auth.Role;
import app.retrofit.knowledge.Visibility;
import app.retrofit.phoenix.StubPhoenix;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/// What Phoenix receives when a reviewer decides on a proposal (triage ADR 0007): one `review` annotation on the trace
/// of the proposal's analysis, sent after the decision is committed, and nothing when nobody judged the proposal.
@ExtendWith(OutputCaptureExtension.class)
class TriageReviewAnnotationTests extends TriageServerContext {

	private static final JsonMapper JSON = JsonMapper.builder().build();

	private static final String TITLE = "Cannot sign in";

	private static final String DESCRIPTION = "Nobody in our workspace can sign in since this morning.";

	@Autowired
	StubPhoenix phoenix;

	@Autowired
	ApplicationContext context;

	@AfterEach
	void restorePhoenix() {
		phoenix.reset();
	}

	@Test
	void approvingRecordsAReviewAnnotationOnTheTraceOfTheProposalsAnalysis() {
		var reference = awaitingReview();
		var proposal = triage(reference).get("proposal");
		clock.shift(Duration.ofMinutes(90));

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposal.get("id").asString()));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var annotation = annotation(proposal);
		assertThat(annotation.get("trace_id").asString()).isEqualTo(proposal.get("traceId").asString());
		assertThat(annotation.get("name").asString()).isEqualTo("review");
		assertThat(annotation.get("annotator_kind").asString()).isEqualTo("HUMAN");
		assertThat(annotation.get("result")).isEqualTo(JSON.readTree("""
				{"label": "approved", "score": 1}"""));
		var metadata = annotation.get("metadata");
		assertThat(metadata.propertyNames()).containsExactly("reviewer_id", "review_reasons",
				"seconds_awaiting_review", "prompt_version", "model_alias");
		assertThat(metadata.get("reviewer_id").asString()).isEqualTo(support.id().toString());
		assertThat(metadata.get("review_reasons")).isEqualTo(JSON.readTree("[\"AMBIGUOUS_CATEGORY\"]"));
		assertThat(metadata.get("seconds_awaiting_review").asLong()).isBetween(5400L, 5430L);
		assertThat(metadata.get("prompt_version").asString()).isEqualTo(proposal.get("promptVersion").asString());
		assertThat(metadata.get("model_alias").asString()).isEqualTo("triage");
	}

	@Test
	void aCorrectionsAnnotationListsExactlyTheChangedFieldsWithTheirProposedAndFinalValues() {
		var reference = awaitingReview();
		var proposal = triage(reference).get("proposal");
		var billing = new TestOrganizations(jdbc).createTeam("Billing-");
		var billingName = jdbc.sql("SELECT name FROM team WHERE id = :id").param("id", billing).query(String.class)
				.single();

		review(supportSession, reference, "correct", Map.of("proposalId", proposal.get("id").asString(), "category",
				"BUG", "priority", "CRITICAL", "teamId", billing.toString()));

		var annotation = annotation(proposal);
		assertThat(annotation.get("result")).isEqualTo(JSON.readTree("""
				{"label": "corrected", "score": 0}"""));
		assertThat(annotation.get("metadata").get("changes")).isEqualTo(JSON.readTree("""
				{"priority": {"proposed": "HIGH", "final": "CRITICAL"},
				 "team": {"proposed": "%s", "final": "%s"}}""".formatted(TEAM, billingName)));
	}

	/// Support staff type the reason freely, so it is masked whatever the chat's switch for its own traces says,
	/// which is off here.
	@Test
	void aDismissalsReasonReachesPhoenixWithItsPersonalDataMasked() {
		var reference = awaitingReview();
		var proposal = triage(reference).get("proposal");
		masker.masking("Greta Lind");

		review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposal.get("id").asString(), "reason", "Greta Lind asked us to leave it."));

		var annotation = annotation(proposal);
		assertThat(annotation.get("result")).isEqualTo(JSON.readTree("""
				{"label": "dismissed", "score": 0, "explanation": "<PERSON> asked us to leave it."}"""));
		assertThat(annotation.get("metadata").has("changes")).isFalse();
	}

	@Test
	void aDismissalsReasonThatCannotBeMaskedIsWithheldAndTheAnnotationIsStillSent(CapturedOutput output) {
		var reference = awaitingReview();
		var proposal = triage(reference).get("proposal");
		masker.failing(true);

		review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposal.get("id").asString(), "reason", "Greta Lind asked us to leave it."));

		assertThat(annotation(proposal).get("result")).isEqualTo(JSON.readTree("""
				{"label": "dismissed", "score": 0, "explanation": "[withheld: masking unavailable]"}"""));
		assertThat(output.getAll()).as("the log never holds a dismissal's reason").doesNotContain("asked us to leave");
	}

	/// Taking a proposal is optional, and an approval made seconds after taking it was hardly read.
	@Test
	void theTimeSinceTakingIsRecordedOnlyWhenTheReviewerWhoDecidedTookTheProposal() {
		var colleague = users.create(Role.SUPPORT);
		var colleagueSession = login(colleague.email(), colleague.password());
		var own = awaitingReview();
		var ownProposal = triage(own).get("proposal");
		var colleagues = awaitingReview();
		var colleaguesProposal = triage(colleagues).get("proposal");
		review(supportSession, own, "take", Map.of());
		review(colleagueSession, colleagues, "take", Map.of());
		clock.shift(Duration.ofSeconds(95));

		review(supportSession, own, "approve", Map.of("proposalId", ownProposal.get("id").asString()));
		review(supportSession, colleagues, "approve", Map.of("proposalId", colleaguesProposal.get("id").asString()));

		assertThat(annotation(ownProposal).get("metadata").get("seconds_since_taken").asLong()).isBetween(95L, 125L);
		assertThat(annotation(colleaguesProposal).get("metadata").has("seconds_since_taken")).isFalse();
	}

	/// Spring Boot configures its own executor, which streams the chat's answers, only while no other executor is a
	/// default candidate.
	@Test
	void theExecutorOfTheAnnotationsLeavesSpringBootsOwnInPlace() {
		assertThat(context.containsBean("applicationTaskExecutor")).isTrue();
	}

	/// A lost annotation is not sent again: while Phoenix is down, it loses the traces of the same minutes.
	@Test
	void aPhoenixThatAnswersAnErrorDoesNotFailTheReviewAndIsLoggedAsAWarning(CapturedOutput output) {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		phoenix.answering(500);

		var approved = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));

		assertThat(approved.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(approved.getBody().get("outcome").asString()).isEqualTo("APPROVED");
		assertThat(logged(output, "The review of proposal " + proposalId
				+ " is not recorded in Phoenix: it answered 500")).contains(" WARN ");
	}

	@Test
	void aStoppedPhoenixDoesNotFailTheReviewAndIsLoggedAsAWarningWithoutTheDismissalsReason(CapturedOutput output) {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		phoenix.stop();

		var dismissed = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId, "reason", "Greta Lind asked us to leave it."));

		assertThat(dismissed.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(dismissed.getBody().get("outcome").asString()).isEqualTo("DISMISSED");
		assertThat(logged(output, "The review of proposal " + proposalId
				+ " is not recorded in Phoenix: java.net.ConnectException")).contains(" WARN ");
		assertThat(output.getAll()).as("the log never holds a dismissal's reason").doesNotContain("asked us to leave");
	}

	/// The app's traces were switched off when the ticket was analysed, or Phoenix restarted and forgot them:
	/// nothing is wrong.
	@Test
	void aTraceThatPhoenixDoesNotKnowIsLoggedAsInformation(CapturedOutput output) {
		var reference = awaitingReview();
		var proposal = triage(reference).get("proposal");
		phoenix.answering(404, "Traces with IDs " + proposal.get("traceId").asString() + " do not exist.");

		var approved = review(supportSession, reference, "approve", Map.of("proposalId", proposal.get("id").asString()));

		assertThat(approved.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(logged(output, "The review of proposal " + proposal.get("id").asString()
				+ " is not recorded in Phoenix: it does not know the trace " + proposal.get("traceId").asString()))
				.contains(" INFO ");
	}

	/// A 404 that does not name the trace comes from a wrong `retrofit.phoenix.url`, such as a proxy's path without
	/// its prefix, and every review would end there.
	@Test
	void aNotFoundThatDoesNotNameTheTraceIsLoggedAsAWarning(CapturedOutput output) {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		phoenix.answering(404, "Not Found");

		review(supportSession, reference, "approve", Map.of("proposalId", proposalId));

		assertThat(logged(output, "The review of proposal " + proposalId
				+ " is not recorded in Phoenix: it answered 404")).contains(" WARN ");
	}

	/// Nobody judged an overridden proposal or one discarded for a changed text, a repeated decision changes nothing
	/// (ADR 0003), and a proposal such as the demo data's has no trace to annotate. The last decision does send,
	/// after all of them.
	@Test
	void aProposalNobodyJudgedOneWithoutATraceAndARepeatedDecisionSendNothing() {
		var overridden = awaitingReview();
		var discarded = awaitingReview();
		var untraced = awaitingReview();
		var repeated = awaitingReview();
		var last = awaitingReview();
		var overriddenId = proposalId(overridden);
		var discardedId = proposalId(discarded);
		var untracedId = proposalId(untraced);
		var repeatedProposal = triage(repeated).get("proposal");
		var repeatedId = repeatedProposal.get("id").asString();
		var lastProposal = triage(last).get("proposal");
		edit(supportSession, overridden, Map.of("priority", "LOW"));
		edit(customerSession, discarded, Map.of("title", "Cannot sign in with SSO"));
		jdbc.sql("UPDATE triage_proposal SET trace_id = NULL WHERE id = :id").param("id", UUID.fromString(untracedId))
				.update();
		review(supportSession, repeated, "approve", Map.of("proposalId", repeatedId));
		annotation(repeatedProposal);

		assertThat(review(supportSession, overridden, "approve", Map.of("proposalId", overriddenId)).getStatusCode())
				.isEqualTo(HttpStatus.CONFLICT);
		assertThat(review(supportSession, discarded, "approve", Map.of("proposalId", discardedId)).getStatusCode())
				.isEqualTo(HttpStatus.CONFLICT);
		assertThat(review(supportSession, untraced, "approve", Map.of("proposalId", untracedId)).getStatusCode())
				.isEqualTo(HttpStatus.OK);
		assertThat(review(supportSession, repeated, "approve", Map.of("proposalId", repeatedId)).getStatusCode())
				.isEqualTo(HttpStatus.OK);
		review(supportSession, last, "approve", Map.of("proposalId", lastProposal.get("id").asString()));
		annotation(lastProposal);

		assertThat(annotations().map(annotation -> annotation.get("identifier").asString()))
				.doesNotContain(overriddenId, discardedId, untracedId)
				.containsOnlyOnce(repeatedId);
	}

	/// The one annotation Phoenix received for this proposal, which names it as its identifier, so that a decision
	/// sent again replaces the annotation rather than adding one. It is sent on another thread once the decision is committed.
	private JsonNode annotation(JsonNode proposal) {
		var id = proposal.get("id").asString();
		return await().atMost(Duration.ofSeconds(5))
				.until(() -> annotations().filter(annotation -> annotation.get("identifier").asString().equals(id))
						.toList(), annotations -> !annotations.isEmpty())
				.getFirst();
	}

	/// Every annotation Phoenix has received, of this suite's decisions and of the suites before it.
	private Stream<JsonNode> annotations() {
		return phoenix.requests().stream().map(request -> {
			assertThat(request.uri()).isEqualTo("/v1/trace_annotations?sync=true");
			var data = JSON.readTree(request.body()).get("data");
			assertThat(data).hasSize(1);
			return data.get(0);
		});
	}

	/// The log line that holds `message`, which the annotation's thread writes once the decision is committed.
	private static String logged(CapturedOutput output, String message) {
		return await().atMost(Duration.ofSeconds(10))
				.until(() -> output.getAll().lines().filter(line -> line.contains(message)).findFirst(),
						Optional::isPresent)
				.orElseThrow();
	}

	private String proposalId(String reference) {
		return triage(reference).get("proposal").get("id").asString();
	}

	/// Raises a ticket and analyses it into a proposal of BUG, HIGH and the suite's team that waits for review
	/// because the model named a doubt.
	private String awaitingReview() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("sso-and-sign-in", new Visibility.Public(), "SSO and sign-in", "Outages", "Text.", 0.1f);
		model.script(answer(proposal("BUG", "HIGH", "Nobody can sign in.", "[\"sso-and-sign-in\"]",
				"[\"AMBIGUOUS_CATEGORY\"]")));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		return reference;
	}

}
