package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.time.Duration;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpMethod;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;

import app.retrofit.auth.Role;
import app.retrofit.knowledge.Visibility;
import tools.jackson.databind.JsonNode;

/// The numbers beside the triage modes over HTTP (triage ADR 0009 and 0010): decided and applied proposals counted per
/// organization and prompt version, each under the mode it was made in, and the agreement of the shadow proposals with
/// what a person decided. The arithmetic is in [TriageNumbersTests]; these
/// tests pin which proposal counts as what. The database is shared, so each test counts on organizations it creates.
class TriageNumbersApiTests extends TriageServerContext {

	private static final String TITLE = "Typo in the daily reminder email";

	private static final String DESCRIPTION = "The reminder says \"You have 3 task due today\".";

	private static final String CLEAR_CUT = proposal("BUG", "LOW", "A wording error that blocks nobody.",
			"[\"notifications\"]", "[]");

	private static final String DOUBTFUL = proposal("BUG", "LOW", "A wording error that blocks nobody.",
			"[\"notifications\"]", "[\"AMBIGUOUS_CATEGORY\"]");

	@Test
	void decidedProposalsAreCountedPerOrganizationAndSplitByPromptVersionWithTheirSharesAndTheOnesWithoutAReviewReason() {
		var review = organization();
		setMode(review, "REVIEW");
		// The earlier prompt version: two clear-cut proposals, both corrected.
		for (var reference : List.of(analysed(CLEAR_CUT), analysed(CLEAR_CUT))) {
			promptVersion(reference, "an-earlier-prompt");
			correct(reference, Map.of("priority", "HIGH"));
		}
		clock.shift(Duration.ofMinutes(1));
		// The current one: clear-cut approved, clear-cut corrected, doubtful approved, doubtful dismissed, and one
		// that still waits.
		approve(analysed(CLEAR_CUT));
		correct(analysed(CLEAR_CUT), Map.of("category", "QUESTION"));
		approve(analysed(DOUBTFUL));
		dismiss(analysed(DOUBTFUL));
		analysed(CLEAR_CUT);

		var automatic = asCustomerOfAnotherOrganization();
		setMode(automatic, "AUTOMATIC");
		var applied = analysed(CLEAR_CUT);
		analysed(CLEAR_CUT);
		analysed(CLEAR_CUT);
		overriddenDuringTheAnalysis();
		var waiting = analysed(DOUBTFUL);

		assertThat(triage(applied).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(triage(waiting).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		var reviewed = versions(review);
		assertThat(reviewed.size()).isEqualTo(2);
		var current = reviewed.stream().filter(version -> !version.get("promptVersion").asString()
				.equals("an-earlier-prompt")).findFirst().orElseThrow();
		assertThat(reviewed.getFirst().get("promptVersion").asString()).as("the newest version first")
				.isEqualTo(current.get("promptVersion").asString());
		assertThat(current.get("review").get("approved").asLong()).isEqualTo(2);
		assertThat(current.get("review").get("corrected").asLong()).isEqualTo(1);
		assertThat(current.get("review").get("dismissed").asLong()).isEqualTo(1);
		assertThat(current.get("review").get("correctionShare").asDouble()).isCloseTo(1.0 / 3, within(1e-9));
		assertThat(current.get("review").get("decidedWithoutReviewReason").asLong()).isEqualTo(2);
		assertThat(current.get("review").get("approvedWithoutReviewReason").asLong()).isEqualTo(1);
		assertThat(current.get("automatic").get("applied").asLong()).isZero();
		var earlier = reviewed.get(1);
		assertThat(earlier.get("promptVersion").asString()).isEqualTo("an-earlier-prompt");
		assertThat(earlier.get("review").get("corrected").asLong()).isEqualTo(2);
		assertThat(earlier.get("review").get("correctionShare").asDouble()).isCloseTo(1.0, within(1e-9));
		var automaticVersions = versions(automatic);
		assertThat(automaticVersions.size()).isEqualTo(1);
		assertThat(automaticVersions.getFirst().get("automatic").get("applied").asLong()).isEqualTo(3);
		assertThat(automaticVersions.getFirst().get("automatic").get("overridden").asLong()).isEqualTo(1);
		assertThat(automaticVersions.getFirst().get("review").get("approved").asLong()).isZero();
		assertThat(automaticVersions.getFirst().get("review").get("correctionShare").isNull()).isTrue();
	}

	@Test
	void aProposalMadeInReviewAndDecidedAfterItsOrganizationMovedToAutomaticCountsUnderReview() {
		var organization = organization();
		setMode(organization, "REVIEW");
		var reference = analysed(CLEAR_CUT);
		setMode(organization, "AUTOMATIC");

		approve(reference);

		var version = versions(organization).getFirst();
		assertThat(version.get("review").get("approved").asLong()).isEqualTo(1);
		assertThat(version.get("automatic").get("applied").asLong()).isZero();
		assertThat(versions(organization)).hasSize(1);
	}

	@Test
	void aProposalMadeInAutomaticModeCountsUnderAutomaticAfterItsOrganizationMovedToReview() {
		var organization = organization();
		setMode(organization, "AUTOMATIC");
		analysed(CLEAR_CUT);
		setMode(organization, "REVIEW");

		var version = versions(organization).getFirst();

		assertThat(version.get("automatic").get("applied").asLong()).isEqualTo(1);
		assertThat(version.get("review").get("approved").asLong()).isZero();
	}

	/// A shadow proposal is in the agreement's numbers and in no review or automatic one, not even once its
	/// organization moved up.
	@Test
	void aShadowProposalIsCountedUnderNeitherReviewNorAutomaticNotEvenAfterItsOrganizationMovedUp() {
		var organization = organization();
		setMode(organization, "SHADOW");
		analysed(CLEAR_CUT);
		setMode(organization, "AUTOMATIC");

		var version = versions(organization).getFirst();

		assertThat(version.get("shadow").get("proposals").asLong()).isEqualTo(1);
		assertThat(version.get("review").get("approved").asLong()).isZero();
		assertThat(version.get("automatic").get("applied").asLong()).isZero();

		setMode(organization, "REVIEW");

		assertThat(versions(organization)).hasSize(1);
		assertThat(versions(organization).getFirst().get("shadow").get("proposals").asLong()).isEqualTo(1);
		assertThat(versions(organization).getFirst().get("review").get("approved").asLong()).isZero();
	}

	/// Three shadow tickets: one sorted as proposed (bug, low, the team), one with a priority one step off, one nobody
	/// gave a team.
	@Test
	void theAgreementOfShadowProposalsIsTheShareOfTheComparedOnesEqualToWhatAPersonDecidedAndANotComparedOneIsNoMiss() {
		var organization = organization();
		setMode(organization, "SHADOW");
		var asProposed = analysed(CLEAR_CUT);
		var oneStepOff = analysed(CLEAR_CUT);
		var unsorted = analysed(CLEAR_CUT);
		sort(asProposed, "BUG", "LOW");
		sort(oneStepOff, "BUG", "NORMAL");
		edit(supportSession, unsorted, Map.of("priority", "CRITICAL"));

		var shadow = versions(organization).getFirst().get("shadow");

		assertThat(shadow.get("proposals").asLong()).isEqualTo(3);
		assertThat(shadow.get("compared").asLong()).isEqualTo(2);
		assertThat(shadow.get("notComparedYet").asLong()).isEqualTo(1);
		assertThat(shadow.get("categoryAgreement").asDouble()).isCloseTo(1.0, within(1e-9));
		assertThat(shadow.get("priorityAgreement").asDouble()).isCloseTo(0.5, within(1e-9));
		assertThat(shadow.get("teamAgreement").asDouble()).isCloseTo(1.0, within(1e-9));
		assertThat(shadow.get("priorityOffByOneStep").asLong()).isEqualTo(1);
		assertThat(shadow.get("withReviewReason").asLong()).isZero();
	}

	@Test
	void aLaterChangeOfASortedTicketsPriorityDoesNotMoveTheNumbers() {
		var organization = organization();
		setMode(organization, "SHADOW");
		var reference = analysed(CLEAR_CUT);
		sort(reference, "BUG", "LOW");
		var before = versions(organization).getFirst().get("shadow");
		assertThat(before.get("priorityAgreement").asDouble()).isCloseTo(1.0, within(1e-9));
		clock.shift(Duration.ofMinutes(5));

		edit(supportSession, reference, Map.of("priority", "CRITICAL"));
		clock.shift(Duration.ofMinutes(5));
		edit(supportSession, reference, Map.of("category", "QUESTION"));

		var after = versions(organization).getFirst().get("shadow");
		assertThat(after).isEqualTo(before);
		assertThat(after.get("categoryAgreement").asDouble()).isCloseTo(1.0, within(1e-9));
		assertThat(after.get("priorityOffByOneStep").asLong()).isZero();
	}

	@Test
	void theAgreementIsSplitByPromptVersionForShadowProposalsOfTwoVersions() {
		var organization = organization();
		setMode(organization, "SHADOW");
		var earlier = analysed(CLEAR_CUT);
		promptVersion(earlier, "an-earlier-prompt");
		sort(earlier, "BUG", "LOW");
		clock.shift(Duration.ofMinutes(1));
		sort(analysed(CLEAR_CUT), "BUG", "CRITICAL");
		analysed(CLEAR_CUT);

		var versions = versions(organization);

		assertThat(versions).hasSize(2);
		var current = versions.getFirst();
		assertThat(current.get("promptVersion").asString()).isNotEqualTo("an-earlier-prompt");
		assertThat(current.get("shadow").get("proposals").asLong()).isEqualTo(2);
		assertThat(current.get("shadow").get("compared").asLong()).isEqualTo(1);
		assertThat(current.get("shadow").get("notComparedYet").asLong()).isEqualTo(1);
		assertThat(current.get("shadow").get("priorityAgreement").asDouble()).isCloseTo(0.0, within(1e-9));
		var earlierVersion = versions.get(1);
		assertThat(earlierVersion.get("promptVersion").asString()).isEqualTo("an-earlier-prompt");
		assertThat(earlierVersion.get("shadow").get("proposals").asLong()).isEqualTo(1);
		assertThat(earlierVersion.get("shadow").get("priorityAgreement").asDouble()).isCloseTo(1.0, within(1e-9));
	}

	@Test
	void aShadowProposalWithAReviewReasonIsCountedAndNothingComparedLeavesTheSharesAbsent() {
		var organization = organization();
		setMode(organization, "SHADOW");
		analysed(DOUBTFUL);

		var shadow = versions(organization).getFirst().get("shadow");

		assertThat(shadow.get("proposals").asLong()).isEqualTo(1);
		assertThat(shadow.get("withReviewReason").asLong()).isEqualTo(1);
		assertThat(shadow.get("compared").asLong()).isZero();
		assertThat(shadow.get("categoryAgreement").isNull()).isTrue();
		assertThat(shadow.get("priorityAgreement").isNull()).isTrue();
		assertThat(shadow.get("teamAgreement").isNull()).isTrue();
	}

	@Test
	void aCorrectionThatChangedNoneOfTheThreeValuesCountsAsApprovedAndNotAsACorrection() {
		var organization = organization();
		setMode(organization, "REVIEW");
		var reference = analysed(CLEAR_CUT);

		correct(reference, Map.of("category", "BUG", "priority", "LOW", "teamId", teamId.toString()));

		var review = versions(organization).getFirst().get("review");
		assertThat(review.get("approved").asLong()).isEqualTo(1);
		assertThat(review.get("corrected").asLong()).isZero();
		assertThat(review.get("correctionShare").asDouble()).isCloseTo(0.0, within(1e-9));
	}

	@Test
	void aProposalMadeInAutomaticModeThatAPersonReviewedForItsReviewReasonIsInNoCount() {
		var organization = organization();
		setMode(organization, "AUTOMATIC");
		approve(analysed(DOUBTFUL));
		analysed(DOUBTFUL);

		assertThat(versions(organization)).isEmpty();
	}

	@Test
	void anOrganizationWhoseProposalsAreAllWaitingHasNoNumbersAtAll() {
		var organization = organization();
		setMode(organization, "REVIEW");
		analysed(CLEAR_CUT);

		var entry = entry(organization);

		assertThat(entry.get("organization").get("name").asString()).startsWith("Test Organization");
		assertThat(entry.get("versions").isEmpty()).isTrue();
	}

	@Test
	void aCustomerReadsNoNumbers() {
		var response = get(customerSession);

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
		assertThat(response.getBody().get("type").asString()).isEqualTo("https://retrofit.app/problems/triage/not-found");
	}

	@Test
	void anAnonymousCallerReadsNoNumbers() {
		assertThat(get(null).getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
	}

	/// Raises a ticket of the customer's organization and analyses it into a proposal the script gives.
	private String analysed(String answer) {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
		model.script(answer(answer));
		worker.processDue();
		return reference;
	}

	/// A clear-cut proposal whose ticket a person changes during the analysis, so that it is overridden.
	private void overriddenDuringTheAnalysis() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
		model.script(after(() -> edit(supportSession, reference, Map.of("priority", "HIGH")), answer(CLEAR_CUT)));
		worker.processDue();
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("OVERRIDDEN");
	}

	/// A person sorts the ticket: gives it the proposal's team with this category and priority, in one change.
	private void sort(String reference, String category, String priority) {
		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "category", category, "priority", priority));
	}

	private void approve(String reference) {
		decide(reference, "approve", Map.of());
	}

	private void correct(String reference, Map<String, String> values) {
		decide(reference, "correct", values);
	}

	private void dismiss(String reference) {
		decide(reference, "dismiss", Map.of("reason", "A duplicate."));
	}

	private void decide(String reference, String command, Map<String, String> body) {
		var withProposal = new HashMap<String, String>(body);
		withProposal.put("proposalId", triage(reference).get("proposal").get("id").asString());
		assertThat(review(supportSession, reference, command, withProposal).getStatusCode()).isEqualTo(HttpStatus.OK);
	}

	/// Makes the proposal of the ticket one of another prompt version, as one stored before a prompt change would be.
	private void promptVersion(String reference, String promptVersion) {
		jdbc.sql("""
				UPDATE triage_proposal SET prompt_version = :promptVersion
				WHERE ticket_id = (SELECT ticket_id FROM triage_state WHERE ticket_reference = :reference)
				""").param("promptVersion", promptVersion).param("reference", reference).update();
	}

	/// The tickets the suite raises from here on are those of a customer of a new organization.
	private UUID asCustomerOfAnotherOrganization() {
		customer = users.create(Role.USER);
		customerSession = login(customer.email(), customer.password());
		return organization();
	}

	private UUID organization() {
		return jdbc.sql("SELECT organization_id FROM app_user WHERE id = :id").param("id", customer.id())
				.query(UUID.class).single();
	}

	private List<JsonNode> versions(UUID organization) {
		return entry(organization).get("versions").valueStream().toList();
	}

	private JsonNode entry(UUID organization) {
		var response = get(supportSession);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		return response.getBody().get("items").valueStream()
				.filter(item -> item.get("organization").get("id").asString().equals(organization.toString()))
				.findFirst().orElseThrow();
	}

	private ResponseEntity<JsonNode> get(@Nullable String session) {
		var request = http().get().uri("/api/triage/numbers");
		if (session != null) {
			request.header(HttpHeaders.COOKIE, "SESSION=" + session);
		}
		return request.retrieve().toEntity(JsonNode.class);
	}

	private void setMode(UUID organization, String mode) {
		var csrf = primeCsrf();
		var response = http().method(HttpMethod.PUT).uri("/api/triage/modes/{organizationId}", organization)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + supportSession)
				.contentType(MediaType.APPLICATION_JSON)
				.body(Map.of("mode", mode))
				.retrieve()
				.toEntity(JsonNode.class);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
	}

}
