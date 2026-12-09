package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.time.Duration;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.junit.jupiter.api.Test;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;

import app.retrofit.TestOrganizations;
import app.retrofit.auth.Role;
import app.retrofit.knowledge.Visibility;
import tools.jackson.databind.JsonNode;

/// The review of a proposal awaiting review (triage ADR 0005): taking it, the three decisions, what each does to the
/// ticket and to the triage, the field rule that invalidates a proposal before it is applied, and the retry of a
/// failed triage.
class TriageReviewTests extends TriageServerContext {

	private static final String TITLE = "Cannot sign in";

	private static final String DESCRIPTION = "Nobody in our workspace can sign in since this morning.";

	private static final String PROBLEMS = "https://retrofit.app/problems/";

	@Test
	void approvingAppliesTheProposedValuesAsTheReviewerAndCompletesTheTriageAsApproved() {
		var reference = awaitingReview();

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var triage = response.getBody();
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("APPROVED");
		var decision = triage.get("proposal").get("decision");
		assertThat(decision.get("decidedBy").get("id").asString()).isEqualTo(support.id().toString());
		assertThat(decision.get("category").asString()).isEqualTo("BUG");
		assertThat(decision.get("priority").asString()).isEqualTo("HIGH");
		assertThat(decision.get("team").get("name").asString()).isEqualTo(TEAM);
		assertThat(decision.get("dismissalReason").isNull()).isTrue();
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "HIGH", teamId.toString());
		assertThat(ticket.get("summary").get("status").asString()).as("triage never changes the status")
				.isEqualTo("NEW");
		assertThat(ticket.get("summary").get("firstResponseAt").isNull()).as("a change of fields is no first response")
				.isTrue();
		assertThat(changes(ticket)).containsExactlyInAnyOrder("CATEGORY by " + support.id(),
				"PRIORITY by " + support.id(), "TEAM by " + support.id());
	}

	@Test
	void correctingAppliesTheReviewersValuesInPlaceOfTheProposedOnesAndKeepsBothApart() {
		var reference = awaitingReview();
		var otherTeam = new TestOrganizations(jdbc).createTeam("Billing-");

		var response = review(supportSession, reference, "correct",
				Map.of("proposalId", proposalId(reference), "priority", "CRITICAL", "teamId", otherTeam.toString()));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var triage = response.getBody();
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("CORRECTED");
		var proposal = triage.get("proposal");
		assertThat(proposal.get("priority").asString()).as("what was proposed stays").isEqualTo("HIGH");
		assertThat(proposal.get("team").get("id").asString()).isEqualTo(teamId.toString());
		assertThat(proposal.get("decision").get("category").asString()).isEqualTo("BUG");
		assertThat(proposal.get("decision").get("priority").asString()).isEqualTo("CRITICAL");
		assertThat(proposal.get("decision").get("team").get("id").asString()).isEqualTo(otherTeam.toString());
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "CRITICAL", otherTeam.toString());
		assertThat(ticket.get("summary").get("status").asString()).isEqualTo("NEW");
		assertThat(ticket.get("summary").get("firstResponseAt").isNull()).isTrue();
		assertThat(changes(ticket)).containsExactlyInAnyOrder("CATEGORY by " + support.id(),
				"PRIORITY by " + support.id(), "TEAM by " + support.id());
	}

	/// Otherwise the share of proposals that needed no correction counts an unchanged one as a miss.
	@Test
	void aCorrectionThatChangesNoneOfTheProposedValuesIsAnApproval() {
		var reference = awaitingReview();

		var response = review(supportSession, reference, "correct",
				Map.of("proposalId", proposalId(reference), "category", "BUG", "teamId", teamId.toString()));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("outcome").asString()).isEqualTo("APPROVED");
	}

	@Test
	void dismissingLeavesTheTicketAsItIsAndRecordsTheReason() {
		var reference = awaitingReview();

		var response = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId(reference), "reason", "  A duplicate of RET-1003.  "));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var triage = response.getBody();
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("DISMISSED");
		var decision = triage.get("proposal").get("decision");
		assertThat(decision.get("decidedBy").get("id").asString()).isEqualTo(support.id().toString());
		assertThat(decision.get("dismissalReason").asString()).isEqualTo("A duplicate of RET-1003.");
		assertThat(decision.get("category").isNull()).isTrue();
		assertThat(decision.get("priority").isNull()).isTrue();
		assertThat(decision.get("team").isNull()).isTrue();
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("QUESTION", "NORMAL", null);
		assertThat(changes(ticket)).isEmpty();
	}

	@Test
	void aTitleChangedSinceTheAnalysisReturnsTheTriageToPendingAnalysisAndAppliesNothing() {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		edit(customerSession, reference, Map.of("title", "Cannot sign in with SSO"));

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/needs-analysis-again");
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);

		model.script(answer(proposal("BUG", "LOW", "Only SSO is affected.", "[]", "[\"AMBIGUOUS_CATEGORY\"]")));
		worker.processDue();

		var again = triage(reference);
		assertThat(again.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(again.get("proposal").get("id").asString()).isNotEqualTo(proposalId);
		assertThat(again.get("proposal").get("priority").asString()).isEqualTo("LOW");
	}

	@Test
	void aDescriptionChangedSinceTheAnalysisReturnsTheTriageToPendingAnalysis() {
		var reference = awaitingReview();
		edit(customerSession, reference, Map.of("description", DESCRIPTION + " Only with SSO."));

		var response = review(supportSession, reference, "correct",
				Map.of("proposalId", proposalId(reference), "priority", "LOW"));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/needs-analysis-again");
		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);
	}

	@Test
	void aCategoryPriorityOrTeamAPersonChangedSinceTheAnalysisOverridesTheProposal() {
		for (var change : List.<Map<String, ?>>of(Map.of("category", "FEATURE_REQUEST"), Map.of("priority", "LOW"),
				Map.of("teamId", new TestOrganizations(jdbc).createTeam("Billing-").toString()))) {
			var reference = awaitingReview();
			edit(supportSession, reference, change);
			var changed = values(ticket(reference));

			var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

			assertThat(response.getStatusCode()).as("%s", change).isEqualTo(HttpStatus.CONFLICT);
			assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/overridden");
			var triage = triage(reference);
			assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
			assertThat(triage.get("outcome").asString()).isEqualTo("OVERRIDDEN");
			assertThat(triage.get("proposal").get("decision").isNull()).as("nobody decided on the proposal").isTrue();
			assertThat(values(ticket(reference))).as("%s", change).isEqualTo(changed);
		}
	}

	@Test
	void aTicketResolvedOrClosedSinceTheAnalysisOverridesTheProposal() {
		var resolved = awaitingReview();
		edit(supportSession, resolved, Map.of("status", "RESOLVED", "resolution", "The identity provider was down."));
		var closed = awaitingReview();
		close(customerSession, closed);

		for (var reference : List.of(resolved, closed)) {
			var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

			assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
			assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/overridden");
			assertThat(triage(reference).get("outcome").asString()).isEqualTo("OVERRIDDEN");
			assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);
		}
	}

	/// A new analysis would propose over the values the person chose.
	@Test
	void aTicketWhoseFieldAndTextBothChangedIsOverriddenNotAnalysedAgain() {
		var reference = awaitingReview();
		edit(customerSession, reference, Map.of("title", "Cannot sign in with SSO"));
		edit(supportSession, reference, Map.of("priority", "CRITICAL"));

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/overridden");
		assertThat(triage(reference).get("outcome").asString()).isEqualTo("OVERRIDDEN");
	}

	/// Both raise the ticket's version, which is why the proposal is checked by its fields.
	@Test
	void aCommentAndANewAssigneeSinceTheAnalysisLeaveTheProposalValid() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		edit(supportSession, reference, Map.of("teamId", teamId.toString()));
		analyse(reference);
		var member = users.create(Role.SUPPORT);
		new TestOrganizations(jdbc).moveSupport(member.id(), teamId);
		edit(supportSession, reference, Map.of("assigneeId", member.id().toString()));
		comment(customerSession, reference, "It still fails.");

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("outcome").asString()).isEqualTo("APPROVED");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "HIGH", teamId.toString());
		assertThat(ticket.get("summary").get("assignee").get("id").asString()).isEqualTo(member.id().toString());
	}

	/// The review reason told the reviewer what approving does.
	@Test
	void approvingAProposalThatMovesAnAssignedTicketToAnotherTeamRemovesItsAssignee() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var otherTeam = new TestOrganizations(jdbc).createTeam("Billing-");
		var member = users.create(Role.SUPPORT);
		new TestOrganizations(jdbc).moveSupport(member.id(), otherTeam);
		edit(supportSession, reference,
				Map.of("teamId", otherTeam.toString(), "assigneeId", member.id().toString()));
		analyse(reference);
		assertThat(triage(reference).get("proposal").get("reviewReasons").valueStream().map(JsonNode::asString))
				.containsExactly("AMBIGUOUS_CATEGORY", "ASSIGNED_IN_OTHER_TEAM");

		var response = review(supportSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("outcome").asString()).isEqualTo("APPROVED");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "HIGH", teamId.toString());
		assertThat(ticket.get("summary").get("assignee").isNull()).isTrue();
	}

	@Test
	void takingAProposalShowsTheReviewerToEveryoneAndKeepsNobodyFromDecidingIt() {
		var reference = awaitingReview();
		var colleague = users.create(Role.SUPPORT);
		var colleagueSession = login(colleague.email(), colleague.password());

		var taken = review(supportSession, reference, "take", Map.of());

		assertThat(taken.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(taken.getBody().get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(taken.getBody().get("reviewer").get("id").asString()).isEqualTo(support.id().toString());
		assertThat(triage(colleagueSession, reference).getBody().get("reviewer").get("id").asString())
				.isEqualTo(support.id().toString());

		var approved = review(colleagueSession, reference, "approve", Map.of("proposalId", proposalId(reference)));

		assertThat(approved.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(approved.getBody().get("proposal").get("decision").get("decidedBy").get("id").asString())
				.isEqualTo(colleague.id().toString());
		assertThat(approved.getBody().get("reviewer").isNull()).as("a decided proposal has no reviewer").isTrue();
	}

	@Test
	void aColleagueTakesOverAProposalSomeoneTook() {
		var reference = awaitingReview();
		var colleague = users.create(Role.SUPPORT);
		review(supportSession, reference, "take", Map.of());

		var taken = review(login(colleague.email(), colleague.password()), reference, "take", Map.of());

		assertThat(taken.getBody().get("reviewer").get("id").asString()).isEqualTo(colleague.id().toString());
	}

	@Test
	void aDecisionOnADecidedProposalIsRefusedAndTheSameDecisionAgainAnswersTheTriageAsItIs() {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		var approved = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));

		var again = review(supportSession, reference, "approve", Map.of("proposalId", proposalId));
		var dismissed = review(supportSession, reference, "dismiss", Map.of("proposalId", proposalId, "reason", "No."));
		var corrected = review(supportSession, reference, "correct",
				Map.of("proposalId", proposalId, "priority", "LOW"));
		var taken = review(supportSession, reference, "take", Map.of());

		assertThat(again.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(again.getBody()).isEqualTo(approved.getBody());
		for (var refused : List.of(dismissed, corrected, taken)) {
			assertThat(refused.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
			assertThat(refused.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/not-awaiting-review");
		}
		assertThat(triage(reference)).isEqualTo(approved.getBody());
		assertThat(values(ticket(reference))).containsExactly("BUG", "HIGH", teamId.toString());
	}

	@Test
	void aDismissalWithTheSameReasonAgainAnswersTheTriageAsItIsAndAnotherReasonIsRefused() {
		var reference = awaitingReview();
		var proposalId = proposalId(reference);
		var dismissed = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId, "reason", "A duplicate."));

		var again = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId, "reason", "A duplicate."));
		var other = review(supportSession, reference, "dismiss", Map.of("proposalId", proposalId, "reason", "Spam."));

		assertThat(again.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(again.getBody()).isEqualTo(dismissed.getBody());
		assertThat(other.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(other.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/not-awaiting-review");
	}

	/// The reviewer decides on what they read: a proposal of a later analysis is not approved unseen.
	@Test
	void aDecisionThatNamesAnEarlierProposalIsRefused() {
		var reference = awaitingReview();
		var earlier = proposalId(reference);
		edit(customerSession, reference, Map.of("title", "Cannot sign in with SSO"));
		review(supportSession, reference, "approve", Map.of("proposalId", earlier));
		model.script(answer(proposal("BUG", "LOW", "Only SSO is affected.", "[]", "[\"AMBIGUOUS_CATEGORY\"]")));
		worker.processDue();

		var response = review(supportSession, reference, "approve", Map.of("proposalId", earlier));

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/not-awaiting-review");
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);
	}

	@Test
	void everyInvalidFieldOfADecisionIsReportedAtOnce() {
		var reference = awaitingReview();
		var correction = new HashMap<String, String>();
		correction.put("category", "INCIDENT");
		correction.put("priority", "URGENT");
		correction.put("teamId", UUID.randomUUID().toString());

		var corrected = review(supportSession, reference, "correct", correction);
		var dismissed = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId(reference), "reason", " "));
		var overlong = review(supportSession, reference, "dismiss",
				Map.of("proposalId", proposalId(reference), "reason", "x".repeat(501)));

		assertThat(corrected.getStatusCode()).isEqualTo(HttpStatus.UNPROCESSABLE_CONTENT);
		assertThat(codes(corrected.getBody())).containsExactly("proposalId field.required",
				"category category.unknown", "priority priority.unknown", "teamId teamId.unknown");
		assertThat(dismissed.getStatusCode()).isEqualTo(HttpStatus.UNPROCESSABLE_CONTENT);
		assertThat(codes(dismissed.getBody())).containsExactly("reason field.required");
		assertThat(codes(overlong.getBody())).containsExactly("reason field.too-long");
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void retryingAFailedTriageReturnsItToPendingAnalysisWithEveryAttemptAheadOfIt() {
		var reference = failed();

		var response = review(supportSession, reference, "retry", Map.of());

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		assertThat(response.getBody().get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(response.getBody().get("failureReason").isNull()).as("the failure belongs to the attempts before")
				.isTrue();
		var invalid = proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]");
		model.script(answer(invalid), answer(invalid), answer(invalid), answer(invalid),
				answer(proposal("BUG", "HIGH", "Sign-in is down.", "[]", "[]")));
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).as("two attempts of three are used")
				.isEqualTo("PENDING_ANALYSIS");
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void retryingATriageThatHasNotFailedIsRefused() {
		var reference = awaitingReview();

		var response = review(supportSession, reference, "retry", Map.of());

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CONFLICT);
		assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/not-failed");
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void aCustomerGetsNotFoundFromEveryCommandOfTheReview() {
		var reference = awaitingReview();
		var decision = Map.of("proposalId", proposalId(reference), "reason", "No.");

		for (var command : List.of("take", "approve", "correct", "dismiss", "retry")) {
			var response = review(customerSession, reference, command, decision);

			assertThat(response.getStatusCode()).as(command).isEqualTo(HttpStatus.NOT_FOUND);
			assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "ticket/not-found");
		}
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	@Test
	void aTicketThatDoesNotExistIsNotFoundAndOneWithoutATriageHasNothingToReview() {
		var withoutTriage = raise(TITLE, DESCRIPTION);
		jdbc.sql("DELETE FROM triage_state").update();
		var decision = Map.of("proposalId", UUID.randomUUID().toString(), "reason", "No.");

		for (var command : List.of("take", "approve", "correct", "dismiss", "retry")) {
			var missing = review(supportSession, "RET-999999", command, decision);
			var refused = review(supportSession, withoutTriage, command, decision);

			assertThat(missing.getStatusCode()).as(command).isEqualTo(HttpStatus.NOT_FOUND);
			assertThat(refused.getStatusCode()).as(command).isEqualTo(HttpStatus.CONFLICT);
			assertThat(refused.getBody().get("type").asString()).isEqualTo(
					PROBLEMS + (command.equals("retry") ? "triage/not-failed" : "triage/not-awaiting-review"));
		}
	}

	/// Raises a ticket and analyses it into a proposal of BUG, HIGH and the suite's team that waits for review
	/// because the model named a doubt.
	private String awaitingReview() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		analyse(reference);
		return reference;
	}

	private void analyse(String reference) {
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("sso-and-sign-in", new Visibility.Public(), "SSO and sign-in", "Outages", "Text.", 0.1f);
		model.script(answer(proposal("BUG", "HIGH", "Nobody can sign in.", "[\"sso-and-sign-in\"]",
				"[\"AMBIGUOUS_CATEGORY\"]")));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
	}

	/// Raises a ticket whose three analyses each end in an answer that stays invalid after its repair.
	private String failed() {
		var reference = raise(TITLE, DESCRIPTION);
		var invalid = answer(proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]"));
		model.script(invalid, invalid, invalid, invalid, invalid, invalid);
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		assertThat(triage(reference).get("state").asString()).isEqualTo("FAILED");
		return reference;
	}

	private String proposalId(String reference) {
		return triage(reference).get("proposal").get("id").asString();
	}

	private void comment(String session, String reference, String body) {
		assertThat(post(session, "/api/tickets/{reference}/comments", reference, Map.of("body", body))
				.getStatusCode()).isEqualTo(HttpStatus.CREATED);
	}

	private void close(String session, String reference) {
		var csrf = primeCsrf();
		var response = http().post().uri("/api/tickets/{reference}/close", reference)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.header(HttpHeaders.IF_MATCH, "\"" + ticket(reference).get("version").asLong() + "\"")
				.contentType(MediaType.APPLICATION_JSON)
				.body(Map.of())
				.retrieve()
				.toEntity(JsonNode.class);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
	}

	private ResponseEntity<JsonNode> post(String session, String uri, String reference, Map<String, ?> body) {
		var csrf = primeCsrf();
		return http().post().uri(uri, reference)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.contentType(MediaType.APPLICATION_JSON)
				.body(body)
				.retrieve()
				.toEntity(JsonNode.class);
	}

	/// The ticket's category, priority and team id.
	private static List<String> values(JsonNode ticket) {
		var summary = ticket.get("summary");
		return Arrays.asList(summary.get("category").asString(null), summary.get("priority").asString(),
				summary.get("team").isNull() ? null : summary.get("team").get("id").asString());
	}

	/// The fields of the audit history's changes with their authors, the ticket's creation left out.
	private static List<String> changes(JsonNode ticket) {
		return ticket.get("history").valueStream()
				.filter(entry -> !entry.get("field").asString().equals("CREATED"))
				.map(entry -> entry.get("field").asString() + " by " + entry.get("actor").get("id").asString())
				.toList();
	}

	private static List<String> codes(JsonNode problem) {
		return problem.get("errors").valueStream()
				.map(error -> error.get("field").asString() + " " + error.get("code").asString())
				.toList();
	}

}
