package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.sql.Timestamp;
import java.time.Duration;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpMethod;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;

import app.retrofit.auth.Role;
import app.retrofit.knowledge.Visibility;
import tools.jackson.databind.JsonNode;

/// The triage mode of an organization (triage ADR 0009): support staff set it, the worker's result is decided by the
/// mode that applies when it lands, and every change is in the history.
class TriageModeTests extends TriageServerContext {

	private static final String TITLE = "Typo in the daily reminder email";

	private static final String DESCRIPTION = "The reminder says \"You have 3 task due today\".";

	private static final String CLEAR_CUT = proposal("BUG", "LOW", "A wording error that blocks nobody.",
			"[\"notifications\"]", "[]");

	/// An answer that cites no source, for a ticket text the suite scripted no close match for.
	private static final String UNSOURCED = proposal("BUG", "LOW", "A wording error that blocks nobody.", "[]", "[]");

	@Test
	void aClearCutProposalOfAnOrganizationInReviewModeAwaitsReviewWithNoReviewReason() {
		setMode(supportSession, organization(), "REVIEW");
		var reference = raiseClearCut();

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("outcome").isNull()).isTrue();
		assertThat(triage.get("proposal").get("reviewReasons").isEmpty()).isTrue();
		assertThat(triage.get("proposal").get("mode").asString()).isEqualTo("REVIEW");
		assertThat(ticket(reference).get("summary").get("team").isNull()).as("nothing was applied").isTrue();
	}

	@Test
	void aClearCutProposalOfAnOrganizationInAutomaticModeIsApplied() {
		setMode(supportSession, organization(), "AUTOMATIC");
		var reference = raiseClearCut();

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(triage.get("proposal").get("mode").asString()).isEqualTo("AUTOMATIC");
		assertThat(ticket(reference).get("summary").get("team").get("id").asString()).isEqualTo(teamId.toString());
	}

	@Test
	void anOrganizationWithoutAStoredModeIsInShadowMode() {
		var organization = organization();
		jdbc.sql("DELETE FROM triage_mode WHERE organization_id = :id").param("id", organization).update();
		var reference = raiseClearCut();

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("outcome").asString()).isEqualTo("SHADOW");
		assertThat(storedModeOfProposal(reference)).isEqualTo("SHADOW");
		assertThat(mode(organization)).isEqualTo("SHADOW");
		assertThat(applying(organization)).isEqualTo("SHADOW");
		assertThat(ticket(reference).get("summary").get("team").isNull()).as("nothing was applied").isTrue();
	}

	@Test
	void aClearCutProposalOfAnOrganizationInShadowModeChangesNothingOnItsTicketAndCompletesItsTriageAsShadow() {
		setMode(supportSession, organization(), "SHADOW");
		var reference = raiseClearCut();

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("SHADOW");
		var ticket = ticket(reference);
		assertThat(ticket.get("summary").get("category").asString()).isEqualTo("QUESTION");
		assertThat(ticket.get("summary").get("priority").asString()).isEqualTo("NORMAL");
		assertThat(ticket.get("summary").get("team").isNull()).isTrue();
		assertThat(ticket.get("history").valueStream()
				.filter(entry -> entry.get("actor").get("name").asString().equals("Retrofit Triage")))
				.as("the triage account wrote nothing").isEmpty();
		assertThat(storedModeOfProposal(reference)).isEqualTo("SHADOW");
	}

	@Test
	void aShadowProposalIsNeverInTheReviewQueueNotEvenOnceItsOrganizationMovesToReview() {
		var organization = organization();
		setMode(supportSession, organization, "SHADOW");
		var reference = raiseClearCut();
		worker.processDue();

		assertThat(reviewQueue()).doesNotContain(reference);

		setMode(supportSession, organization, "REVIEW");
		worker.processDue();

		assertThat(reviewQueue()).doesNotContain(reference);
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("SHADOW");
	}

	/// Hidden by the endpoint, not by the panel (triage ADR 0010): a value the API returns is not hidden.
	@Test
	void theTriageEndpointReturnsNoValueRationaleOrSourceOfAShadowProposal() {
		setMode(supportSession, organization(), "SHADOW");
		var reference = raiseClearCut();
		worker.processDue();

		var response = triage(supportSession, reference);

		var triage = response.getBody();
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("shadowProposal").asBoolean()).as("a proposal is kept in shadow").isTrue();
		assertThat(triage.get("proposal").isNull()).isTrue();
		assertThat(triage.toString()).doesNotContain("A wording error that blocks nobody.")
				.doesNotContain("notifications").doesNotContain(teamId.toString());
	}

	@Test
	void theTriageEndpointSaysNoProposalIsKeptInShadowForATriageThatIsNotInShadow() {
		setMode(supportSession, organization(), "AUTOMATIC");
		var reference = raiseClearCut();
		worker.processDue();

		var triage = triage(reference);

		assertThat(triage.get("shadowProposal").asBoolean()).isFalse();
		assertThat(triage.get("proposal").isNull()).isFalse();
	}

	@Test
	void aShadowProposalWithAReviewReasonKeepsItsReviewReasonsAndStillDoesNotWaitForReview() {
		setMode(supportSession, organization(), "SHADOW");
		var reference = raiseClearCut();
		model.script(answer(proposal("BUG", "LOW", "A wording error.", "[\"notifications\"]",
				"[\"AMBIGUOUS_CATEGORY\"]")));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("SHADOW");
		assertThat(reviewQueue()).doesNotContain(reference);
		assertThat(jdbc.sql("""
				SELECT array_to_string(p.review_reasons, ',') FROM triage_proposal p
				JOIN triage_state s ON s.ticket_id = p.ticket_id WHERE s.ticket_reference = :reference""")
				.param("reference", reference).query(String.class).single())
				.as("the endpoint hides them, so the table is read")
				.isEqualTo("AMBIGUOUS_CATEGORY");
	}

	@Test
	void aCeilingOfShadowTurnsAnAutomaticOrganizationsNextProposalIntoAShadowProposal() {
		var organization = organization();
		setMode(supportSession, organization, "AUTOMATIC");
		setCeiling(supportSession, "SHADOW");
		var reference = raiseClearCut();

		worker.processDue();

		assertThat(triage(reference).get("outcome").asString()).isEqualTo("SHADOW");
		assertThat(storedModeOfProposal(reference)).isEqualTo("SHADOW");
		assertThat(mode(organization)).as("the stored mode").isEqualTo("AUTOMATIC");
		assertThat(applying(organization)).isEqualTo("SHADOW");
		assertThat(ticket(reference).get("summary").get("team").isNull()).isTrue();
	}

	/// A shadow triage is completed, so nothing claims it again: the model is called once, whatever the lease and the
	/// retry delay (a bug of this kind costs a model call per lease).
	@Test
	void aShadowTriageIsAnalysedOnce() {
		setMode(supportSession, organization(), "SHADOW");
		var reference = raiseClearCut();
		worker.processDue();
		assertThat(model.prompts()).hasSize(1);

		worker.processDue();
		clock.shift(properties.lease().plusSeconds(1));
		worker.processDue();
		clock.shift(Duration.ofHours(1));
		worker.processDue();

		assertThat(model.prompts()).as("no further model call").hasSize(1);
		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("SHADOW");
		assertThat(jdbc.sql("""
				SELECT count(*) FROM triage_proposal p JOIN triage_state s ON s.ticket_id = p.ticket_id
				WHERE s.ticket_reference = :reference""").param("reference", reference).query(Long.class).single())
				.isOne();
	}

	/// A proposal records the text it was made for. A ticket whose text is that again is not analysed again, however
	/// its triage came back to pending analysis: the proposal is valid, and a person decides it.
	@Test
	void aTicketWithAStoredProposalForItsCurrentTextIsNeverAnalysedAgain() {
		setMode(supportSession, organization(), "REVIEW");
		var reference = raiseClearCut();
		worker.processDue();
		var proposalId = triage(reference).get("proposal").get("id").asString();
		edit(customerSession, reference, Map.of("title", "Reminder email has a typo"));
		var stale = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));
		assertThat(stale.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		edit(customerSession, reference, Map.of("title", TITLE));

		worker.processDue();

		assertThat(model.prompts()).as("no further model call").hasSize(1);
		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("proposal").get("id").asString()).isEqualTo(proposalId);
	}

	/// The state a shadow triage was left in where it was put back to pending analysis: completed again, at no cost.
	@Test
	void aShadowTriagePutBackToPendingAnalysisIsCompletedAgainWithoutAnalysis() {
		setMode(supportSession, organization(), "SHADOW");
		var reference = raiseClearCut();
		worker.processDue();
		putBackToPendingAnalysis(reference);

		worker.processDue();

		assertThat(model.prompts()).as("no further model call").hasSize(1);
		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("SHADOW");
	}

	/// Only the latest proposal counts: when the ticket's text returns to one an older proposal was made for, a
	/// newer one made for another text covers it no more, so the ticket is analysed and never loops through the
	/// stale answer of its review.
	@Test
	void aTextTheLatestProposalWasNotMadeForIsAnalysedEvenWhenAnOlderProposalWasMadeForIt() {
		setMode(supportSession, organization(), "REVIEW");
		var reference = raiseClearCut();
		worker.processDue();
		var first = triage(reference).get("proposal").get("id").asString();
		edit(customerSession, reference, Map.of("title", "Reminder email has a typo"));
		assertThat(review(supportSession, reference, "approve", Map.of("proposalId", first)).getStatusCode())
				.isEqualTo(HttpStatus.CONFLICT);
		model.script(answer(UNSOURCED));
		worker.processDue();
		var second = triage(reference).get("proposal").get("id").asString();
		edit(customerSession, reference, Map.of("title", TITLE));
		assertThat(review(supportSession, reference, "approve", Map.of("proposalId", second)).getStatusCode())
				.isEqualTo(HttpStatus.CONFLICT);
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");

		model.script(answer(UNSOURCED));
		worker.processDue();

		assertThat(model.prompts()).as("the text is analysed").hasSize(1);
		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		var third = triage.get("proposal").get("id").asString();
		assertThat(List.of(first, second)).doesNotContain(third);
		assertThat(review(supportSession, reference, "approve", Map.of("proposalId", third)).getStatusCode())
				.isEqualTo(HttpStatus.OK);
	}

	/// A proposal already applied is not put in the review queue by a state that came back to pending analysis: the
	/// triage is completed as it was.
	@Test
	void anAppliedProposalOfAStatePutBackToPendingAnalysisCompletesTheTriageAsAppliedAndStaysOutOfTheQueue() {
		setMode(supportSession, organization(), "AUTOMATIC");
		var reference = raiseClearCut();
		worker.processDue();
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		putBackToPendingAnalysis(reference);

		worker.processDue();

		assertThat(model.prompts()).as("no further model call").hasSize(1);
		assertThat(triage(reference).get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(reviewQueue()).doesNotContain(reference);
	}

	@Test
	void aDecidedProposalOfAStatePutBackToPendingAnalysisCompletesTheTriageWithTheOutcomeOfTheDecision() {
		setMode(supportSession, organization(), "REVIEW");
		var reference = raiseClearCut();
		worker.processDue();
		var proposalId = triage(reference).get("proposal").get("id").asString();
		assertThat(review(supportSession, reference, "correct", Map.of("proposalId", proposalId, "priority", "HIGH"))
				.getStatusCode()).isEqualTo(HttpStatus.OK);
		putBackToPendingAnalysis(reference);

		worker.processDue();

		assertThat(model.prompts()).as("no further model call").hasSize(1);
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("CORRECTED");
		assertThat(reviewQueue()).doesNotContain(reference);
	}

	@Test
	void aProposalThatWaitedInReviewModeStillWaitsOnceTheOrganizationIsInAutomaticAndTheNextTicketIsApplied() {
		setMode(supportSession, organization(), "REVIEW");
		var waiting = raiseClearCut();
		worker.processDue();

		setMode(supportSession, organization(), "AUTOMATIC");
		var next = raiseClearCut();
		worker.processDue();

		assertThat(triage(waiting).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage(waiting).get("proposal").get("mode").asString()).isEqualTo("REVIEW");
		assertThat(triage(next).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
	}

	/// The mode that applies when the result lands decides, not the one the claim read.
	@Test
	void aModeChangedDuringTheAnalysisDecidesWhatItsResultDoes() {
		var reference = raiseClearCut();
		model.script(after(() -> setMode(supportSession, organization(), "REVIEW"),
				answer(CLEAR_CUT)));

		worker.processDue();

		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage(reference).get("proposal").get("mode").asString()).isEqualTo("REVIEW");
	}

	@Test
	void twoChangesByTwoSupportStaffMembersAreInTheHistoryWithAuthorTimeBeforeAndAfter() {
		var organization = organization();
		var other = users.create(Role.SUPPORT, "Second Support");
		var otherSession = login(other.email(), other.password());
		var start = clock.instant();
		setMode(supportSession, organization, "REVIEW");
		clock.shift(Duration.ofMinutes(7));
		setMode(otherSession, organization, "AUTOMATIC");
		var end = clock.instant();

		var changes = changesOf(organization);

		assertThat(changes).hasSize(2);
		var latest = changes.get(0);
		assertThat(latest.get("changedBy").get("id").asString()).isEqualTo(other.id().toString());
		assertThat(latest.get("changedBy").get("name").asString()).isEqualTo("Second Support");
		assertThat(latest.get("before").asString()).isEqualTo("REVIEW");
		assertThat(latest.get("after").asString()).isEqualTo("AUTOMATIC");
		assertThat(Instant.parse(latest.get("changedAt").asString()))
				.isBetween(start.plus(Duration.ofMinutes(7)).truncatedTo(ChronoUnit.MICROS), end);
		var earliest = changes.get(1);
		assertThat(earliest.get("changedBy").get("id").asString()).isEqualTo(support.id().toString());
		assertThat(earliest.get("before").asString()).as("the mode the suite gave the organization")
				.isEqualTo("AUTOMATIC");
		assertThat(earliest.get("after").asString()).isEqualTo("REVIEW");
		assertThat(Instant.parse(earliest.get("changedAt").asString()))
				.isBetween(start.truncatedTo(ChronoUnit.MICROS), start.plus(Duration.ofMinutes(1)));
		assertThat(earliest.get("organization").get("id").asString()).isEqualTo(organization.toString());
	}

	@Test
	void settingTheModeAnOrganizationHasLeavesNoChangeInTheHistory() {
		var organization = organization();
		setMode(supportSession, organization, "REVIEW");
		setMode(supportSession, organization, "REVIEW");

		assertThat(changesOf(organization)).hasSize(1);
	}

	@Test
	void theModesListsEveryOrganizationWithItsMode() {
		var organization = organization();
		setMode(supportSession, organization, "REVIEW");

		var response = get(supportSession, "/api/triage/modes");

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var row = response.getBody().get("items").valueStream()
				.filter(item -> item.get("organization").get("id").asString().equals(organization.toString()))
				.findFirst().orElseThrow();
		assertThat(row.get("organization").get("name").asString()).startsWith("Test Organization");
		assertThat(row.get("mode").asString()).isEqualTo("REVIEW");
	}

	@Test
	void aModeOutsideTheOnesThatExistAndAnUnknownOrganizationAreRefused() {
		var organization = organization();

		var unknownMode = put(supportSession, organization, Map.of("mode", "OFF"));
		var blankMode = put(supportSession, organization, Map.of("mode", " "));
		var unknownOrganization = put(supportSession, UUID.randomUUID(), Map.of("mode", "REVIEW"));

		assertThat(unknownMode.getStatusCode()).isEqualTo(HttpStatus.UNPROCESSABLE_CONTENT);
		assertThat(unknownMode.getBody().get("errors").get(0).get("code").asString()).isEqualTo("mode.unknown");
		assertThat(blankMode.getBody().get("errors").get(0).get("code").asString()).isEqualTo("field.required");
		assertThat(unknownOrganization.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
		assertThat(unknownOrganization.getBody().get("type").asString())
				.isEqualTo("https://retrofit.app/problems/organization/not-found");
		assertThat(mode(organization)).isEqualTo("AUTOMATIC");
	}

	@Test
	void aCustomerReadsAndChangesNothing() {
		var organization = organization();

		for (var response : new ResponseEntity<?>[] { get(customerSession, "/api/triage/modes"),
				get(customerSession, "/api/triage/mode-changes"),
				put(customerSession, organization, Map.of("mode", "REVIEW")) }) {
			assertThat(response.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
			assertThat(((JsonNode) response.getBody()).get("type").asString())
					.isEqualTo("https://retrofit.app/problems/triage/not-found");
		}
		assertThat(mode(organization)).isEqualTo("AUTOMATIC");
		assertThat(changesOf(organization)).isEmpty();
	}

	@Test
	void anAnonymousCallerReadsAndChangesNothing() {
		var organization = organization();

		assertThat(get(null, "/api/triage/modes").getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(get(null, "/api/triage/mode-changes").getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(put(null, organization, Map.of("mode", "REVIEW")).getStatusCode())
				.isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(mode(organization)).isEqualTo("AUTOMATIC");
	}

	/// The ceiling is one row for the whole app, and the shared database keeps it after a test.
	@AfterEach
	void liftTheCeiling() {
		jdbc.sql("DELETE FROM triage_ceiling").update();
	}

	@Test
	void underACeilingOfStoppedTheWorkerRunsTheTriageStaysPendingAndTheModelIsNotCalledUntilTheCeilingIsLifted() {
		setCeiling(supportSession, "STOPPED");
		var reference = raiseClearCut();

		worker.processDue();

		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(model.prompts()).as("the model is not called").isEmpty();

		setCeiling(supportSession, "AUTOMATIC");
		worker.processDue();

		assertThat(triage(reference).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
	}

	@Test
	void anOrganizationInAutomaticModeUnderACeilingOfReviewHasItsClearCutProposalWaitAndItsStoredModeIsNeverChanged() {
		var organization = organization();
		setMode(supportSession, organization, "AUTOMATIC");
		setCeiling(supportSession, "REVIEW");
		var waiting = raiseClearCut();

		worker.processDue();

		var triage = triage(waiting);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("proposal").get("reviewReasons").isEmpty()).isTrue();
		assertThat(triage.get("proposal").get("mode").asString()).as("the mode that applied").isEqualTo("REVIEW");
		assertThat(mode(organization)).as("the stored mode").isEqualTo("AUTOMATIC");
		assertThat(applying(organization)).isEqualTo("REVIEW");

		setCeiling(supportSession, "AUTOMATIC");
		var next = raiseClearCut();
		worker.processDue();

		assertThat(triage(next).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(triage(waiting).get("state").asString()).as("a waiting proposal keeps waiting")
				.isEqualTo("AWAITING_REVIEW");
		assertThat(mode(organization)).isEqualTo("AUTOMATIC");
		assertThat(applying(organization)).isEqualTo("AUTOMATIC");
	}

	@Test
	void aCeilingAboveAnOrganizationsModeChangesNothingForIt() {
		var organization = organization();
		setMode(supportSession, organization, "REVIEW");
		setCeiling(supportSession, "AUTOMATIC");

		assertThat(applying(organization)).isEqualTo("REVIEW");
	}

	@Test
	void whenOneOrganizationIsStoppedAndAnotherIsNotOnlyTheOthersTicketIsAnalysed() {
		var other = users.create(Role.USER);
		var otherSession = login(other.email(), other.password());
		setMode(supportSession, jdbc.sql("SELECT organization_id FROM app_user WHERE id = :id").param("id", other.id())
				.query(UUID.class).single(), "AUTOMATIC");
		setMode(supportSession, organization(), "STOPPED");
		var stopped = raise("Cannot sign in", "Nobody can sign in.");
		var running = raiseClearCut(otherSession);

		worker.processDue();

		assertThat(triage(stopped).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(triage(running).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(model.prompts()).as("one analysis: the stopped organization's ticket was not claimed").hasSize(1);
	}

	/// The result of an analysis that finishes while the mode that applies is stopped is thrown away, and the triage
	/// is due again at once: a stopped organization's states are not claimed, so nothing loops.
	@Test
	void aModeThatDropsToStoppedDuringTheAnalysisStoresNoProposalAndUsesNoAttempt() {
		var organization = organization();
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
		var invalid = answer(proposal("BUG", "LOW", "Wording.", "[\"invented-source\"]", "[]"));
		model.script(invalid, invalid);
		worker.processDue();
		assertThat(attempts(reference)).as("the attempt the invalid answer used").isOne();
		clock.shift(Duration.ofSeconds(31));
		model.script(after(() -> setMode(supportSession, organization, "STOPPED"), answer(CLEAR_CUT)));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(triage.get("proposal").isNull()).as("no proposal is stored").isTrue();
		assertThat(jdbc.sql("""
				SELECT count(*) FROM triage_proposal p JOIN triage_state s ON s.ticket_id = p.ticket_id
				WHERE s.ticket_reference = :reference""").param("reference", reference).query(Long.class).single())
				.isZero();
		assertThat(attempts(reference)).as("no attempt is used").isOne();
		assertThat(ticket(reference).get("summary").get("team").isNull()).isTrue();

		worker.processDue();
		assertThat(model.prompts()).as("stopped: the next run claims nothing").hasSize(1);

		setMode(supportSession, organization, "AUTOMATIC");
		model.script(answer(CLEAR_CUT));
		worker.processDue();

		assertThat(triage(reference).get("outcome").asString()).as("analysed at once, with no delay")
				.isEqualTo("APPLIED_AUTOMATICALLY");
	}

	@Test
	void aProposalAwaitingReviewIsApprovedAndAppliedWhileTriageIsStopped() {
		setMode(supportSession, organization(), "REVIEW");
		var reference = raiseClearCut();
		worker.processDue();
		setCeiling(supportSession, "STOPPED");
		var proposalId = triage(reference).get("proposal").get("id").asString();

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("outcome").asString()).isEqualTo("APPROVED");
		assertThat(ticket(reference).get("summary").get("team").get("id").asString()).isEqualTo(teamId.toString());
	}

	@Test
	void aRetryOfAFailedTriageIsAcceptedWhileTriageIsStoppedAndWaitsAsPendingAnalysis() {
		var reference = raise(TITLE, DESCRIPTION);
		var invalid = answer(proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]"));
		model.script(invalid, invalid, invalid, invalid, invalid, invalid);
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("FAILED");
		setCeiling(supportSession, "STOPPED");

		var response = review(supportSession, reference, "retry", Map.of());
		worker.processDue();

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(model.prompts()).as("the six calls that failed it, and none after").hasSize(6);
	}

	@Test
	void aChangeOfTheCeilingIsInTheHistoryWithAuthorTimeBeforeAndAfter() {
		var start = clock.instant();

		setCeiling(supportSession, "STOPPED");
		clock.shift(Duration.ofMinutes(3));
		setCeiling(supportSession, "REVIEW");
		setCeiling(supportSession, "REVIEW");

		var changes = ceilingChangesBy(support.id());
		assertThat(changes).as("setting the value it has changes nothing").hasSize(2);
		var latest = changes.get(0);
		assertThat(latest.get("organization").isNull()).as("a change of the ceiling names no organization").isTrue();
		assertThat(latest.get("before").asString()).isEqualTo("STOPPED");
		assertThat(latest.get("after").asString()).isEqualTo("REVIEW");
		assertThat(Instant.parse(latest.get("changedAt").asString()))
				.isBetween(start.plus(Duration.ofMinutes(3)).truncatedTo(ChronoUnit.MICROS), clock.instant());
		var earliest = changes.get(1);
		assertThat(earliest.get("before").asString()).as("automatic is the default ceiling").isEqualTo("AUTOMATIC");
		assertThat(earliest.get("after").asString()).isEqualTo("STOPPED");
	}

	@Test
	void theModesListShowsTheCeilingAndTheModeThatAppliesToEachOrganization() {
		var organization = organization();
		setMode(supportSession, organization, "AUTOMATIC");
		setCeiling(supportSession, "REVIEW");

		var body = get(supportSession, "/api/triage/modes").getBody();

		assertThat(body.get("ceiling").asString()).isEqualTo("REVIEW");
		var row = body.get("items").valueStream()
				.filter(item -> item.get("organization").get("id").asString().equals(organization.toString()))
				.findFirst().orElseThrow();
		assertThat(row.get("mode").asString()).isEqualTo("AUTOMATIC");
		assertThat(row.get("applying").asString()).isEqualTo("REVIEW");
	}

	@Test
	void aCeilingOutsideTheModesThatExistIsRefusedAndACustomerAndAnAnonymousCallerChangeNothing() {
		var unknown = putCeiling(supportSession, Map.of("mode", "OFF"));
		var customerAttempt = putCeiling(customerSession, Map.of("mode", "STOPPED"));
		var anonymousAttempt = putCeiling(null, Map.of("mode", "STOPPED"));

		assertThat(unknown.getStatusCode()).isEqualTo(HttpStatus.UNPROCESSABLE_CONTENT);
		assertThat(unknown.getBody().get("errors").get(0).get("code").asString()).isEqualTo("mode.unknown");
		assertThat(customerAttempt.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
		assertThat(customerAttempt.getBody().get("type").asString())
				.isEqualTo("https://retrofit.app/problems/triage/not-found");
		assertThat(anonymousAttempt.getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(get(supportSession, "/api/triage/modes").getBody().get("ceiling").asString())
				.isEqualTo("AUTOMATIC");
	}

	/// A ticket of the customer's organization whose analysis the script answers clear-cut.
	private String raiseClearCut() {
		return raiseClearCut(customerSession);
	}

	private String raiseClearCut(String session) {
		var reference = raise(session, TITLE, DESCRIPTION, "QUESTION");
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
		model.script(answer(CLEAR_CUT));
		return reference;
	}

	private UUID organization() {
		return jdbc.sql("SELECT organization_id FROM app_user WHERE id = :id").param("id", customer.id())
				.query(UUID.class).single();
	}

	/// The mode of the organization as the modes list gives it.
	private String mode(UUID organization) {
		return get(supportSession, "/api/triage/modes").getBody().get("items").valueStream()
				.filter(item -> item.get("organization").get("id").asString().equals(organization.toString()))
				.findFirst().orElseThrow().get("mode").asString();
	}

	/// The changes of one organization, the latest first: the shared database holds every other suite's.
	private List<JsonNode> changesOf(UUID organization) {
		var response = get(supportSession, "/api/triage/mode-changes?size=100");
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		return response.getBody().get("items").valueStream()
				.filter(item -> !item.get("organization").isNull()
						&& item.get("organization").get("id").asString().equals(organization.toString()))
				.toList();
	}

	/// The mode that applies to the organization, as the modes list gives it.
	private String applying(UUID organization) {
		return get(supportSession, "/api/triage/modes").getBody().get("items").valueStream()
				.filter(item -> item.get("organization").get("id").asString().equals(organization.toString()))
				.findFirst().orElseThrow().get("applying").asString();
	}

	/// A triage that was completed and is due again: what a defect that returns a settled triage for analysis leaves.
	private void putBackToPendingAnalysis(String reference) {
		jdbc.sql("""
				UPDATE triage_state
				SET state = 'PENDING_ANALYSIS', outcome = NULL, next_attempt_at = :due
				WHERE ticket_reference = :reference""")
				.param("due", Timestamp.from(clock.instant()))
				.param("reference", reference)
				.update();
	}

	/// The references in the review queue: the suite starts with no triage state, so the queue holds only its own.
	private List<String> reviewQueue() {
		return get(supportSession, "/api/triage/review-queue?size=100").getBody().get("items").valueStream()
				.map(entry -> entry.get("ticket").get("reference").asString()).toList();
	}

	/// The mode the ticket's latest proposal was stored with, which the endpoint hides for a shadow proposal.
	private String storedModeOfProposal(String reference) {
		return jdbc.sql("""
				SELECT p.mode FROM triage_proposal p JOIN triage_state s ON s.ticket_id = p.ticket_id
				WHERE s.ticket_reference = :reference ORDER BY p.created_at DESC LIMIT 1""")
				.param("reference", reference).query(String.class).single();
	}

	private int attempts(String reference) {
		return jdbc.sql("SELECT attempts FROM triage_state WHERE ticket_reference = :reference")
				.param("reference", reference).query(Integer.class).single();
	}

	/// The changes of the ceiling a support staff member made, the latest first: the shared database holds every
	/// other suite's.
	private List<JsonNode> ceilingChangesBy(UUID author) {
		var response = get(supportSession, "/api/triage/mode-changes?size=100");
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		return response.getBody().get("items").valueStream()
				.filter(item -> item.get("organization").isNull()
						&& item.get("changedBy").get("id").asString().equals(author.toString()))
				.toList();
	}

	private void setCeiling(String session, String mode) {
		var response = putCeiling(session, Map.of("mode", mode));
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("mode").asString()).isEqualTo(mode);
	}

	private ResponseEntity<JsonNode> putCeiling(@Nullable String session, Map<String, ?> body) {
		var csrf = primeCsrf();
		return http().method(HttpMethod.PUT).uri("/api/triage/ceiling")
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + (session == null ? "" : "; SESSION=" + session))
				.contentType(MediaType.APPLICATION_JSON)
				.body(body)
				.retrieve()
				.toEntity(JsonNode.class);
	}

	private void setMode(String session, UUID organization, String mode) {
		var response = put(session, organization, Map.of("mode", mode));
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("mode").asString()).isEqualTo(mode);
		assertThat(response.getBody().get("organization").get("id").asString()).isEqualTo(organization.toString());
	}

	private ResponseEntity<JsonNode> get(@Nullable String session, String uri) {
		var request = http().get().uri(uri);
		if (session != null) {
			request.header(HttpHeaders.COOKIE, "SESSION=" + session);
		}
		return request.retrieve().toEntity(JsonNode.class);
	}

	private ResponseEntity<JsonNode> put(@Nullable String session, UUID organization, Map<String, ?> body) {
		var csrf = primeCsrf();
		return http().method(HttpMethod.PUT).uri("/api/triage/modes/{organizationId}", organization)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + (session == null ? "" : "; SESSION=" + session))
				.contentType(MediaType.APPLICATION_JSON)
				.body(body)
				.retrieve()
				.toEntity(JsonNode.class);
	}

}
