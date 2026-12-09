package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.Test;

import app.retrofit.TestOrganizations;
import app.retrofit.auth.Role;
import app.retrofit.knowledge.Visibility;
import tools.jackson.databind.JsonNode;

/// Automatic application (triage ADR 0005): a clear-cut proposal is written to its ticket right after the analysis,
/// as the triage account, and a proposal with a review reason is left for a person.
class TriageAutoApplyTests extends TriageServerContext {

	private static final String TITLE = "Typo in the daily reminder email";

	private static final String DESCRIPTION = "The reminder says \"You have 3 task due today\".";

	private static final String CLEAR_CUT = proposal("BUG", "LOW", "A wording error that blocks nobody.",
			"[\"notifications\"]", "[]");

	@Test
	void aClearCutProposalIsAppliedAsTheTriageAccountWithoutChangingTheStatusOrTheFirstResponse() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		closeMatch();
		model.script(answer(CLEAR_CUT));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(triage.get("proposal").get("reviewReasons").isEmpty()).isTrue();
		assertThat(triage.get("proposal").get("decision").isNull()).as("no person decided").isTrue();
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "LOW", teamId.toString());
		assertThat(ticket.get("summary").get("status").asString()).isEqualTo("NEW");
		assertThat(ticket.get("summary").get("firstResponseAt").isNull()).isTrue();
		assertThat(ticket.get("history").valueStream()
				.filter(entry -> !entry.get("field").asString().equals("CREATED"))
				.map(entry -> entry.get("field").asString() + " by " + entry.get("actor").get("name").asString()))
				.containsExactlyInAnyOrder("CATEGORY by Retrofit Triage", "PRIORITY by Retrofit Triage",
						"TEAM by Retrofit Triage");
	}

	@Test
	void aProposalWithADoubtACriticalPriorityOrNoCloseMatchIsNotApplied() {
		var doubted = raise(TITLE, DESCRIPTION, "QUESTION");
		var critical = raise(TITLE, DESCRIPTION, "QUESTION");
		closeMatch();
		model.script(answer(proposal("BUG", "LOW", "A wording error.", "[]", "[\"AMBIGUOUS_CATEGORY\"]")),
				answer(proposal("BUG", "CRITICAL", "Nobody gets a reminder.", "[]", "[]")));
		worker.processDue();
		knowledge.clear();
		var unmatched = raise(TITLE, DESCRIPTION, "QUESTION");
		model.script(answer(CLEAR_CUT.replace("[\"notifications\"]", "[]")));
		worker.processDue();

		assertThat(reviewReasons(doubted)).containsExactly("AMBIGUOUS_CATEGORY");
		assertThat(reviewReasons(critical)).containsExactly("CRITICAL_PRIORITY");
		assertThat(reviewReasons(unmatched)).containsExactly("NO_CLOSE_MATCH");
		for (var reference : List.of(doubted, critical, unmatched)) {
			var triage = triage(reference);
			assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
			assertThat(triage.get("outcome").isNull()).isTrue();
			assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);
		}
	}

	@Test
	void aTicketWhoseFieldsAPersonChangedDuringTheAnalysisIsNotOverwrittenAndItsTriageIsOverridden() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		closeMatch();
		model.script(after(() -> edit(supportSession, reference, Map.of("priority", "HIGH")), answer(CLEAR_CUT)));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("COMPLETED");
		assertThat(triage.get("outcome").asString()).isEqualTo("OVERRIDDEN");
		assertThat(triage.get("proposal").get("priority").asString()).as("the proposal stays as history")
				.isEqualTo("LOW");
		assertThat(values(ticket(reference))).containsExactly("QUESTION", "HIGH", null);
	}

	@Test
	void aTicketWhoseTextChangedDuringTheAnalysisIsAnalysedAgain() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		closeMatch();
		model.script(after(() -> edit(customerSession, reference, Map.of("title", "Typo in the weekly digest")),
				answer(CLEAR_CUT)),
				answer(proposal("BUG", "LOW", "A wording error in the digest.", "[]", "[\"AMBIGUOUS_CATEGORY\"]")));

		worker.processDue();

		assertThat(triage(reference).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(values(ticket(reference))).containsExactly("QUESTION", "NORMAL", null);

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("proposal").get("rationale").asString()).isEqualTo("A wording error in the digest.");
	}

	/// Another worker took the state and applied its own proposal: the late result is dropped whole, its values too.
	@Test
	void aClearCutProposalThatComesAfterItsLeaseRanOutIsNotApplied() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		closeMatch();
		model.script(after(() -> {
			clock.shift(properties.lease().plusSeconds(1));
			worker.processDue();
		}, answer(proposal("BUG", "HIGH", "The slow worker's answer.", "[\"notifications\"]", "[]"))),
				answer(CLEAR_CUT));

		worker.processDue();

		assertThat(triage(reference).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "LOW", teamId.toString());
		assertThat(ticket.get("history").valueStream()
				.filter(entry -> entry.get("field").asString().equals("PRIORITY"))).hasSize(1);
	}

	/// A ticket's team never changes without its assignee being removed, and here nobody would have decided that.
	@Test
	void aProposalThatWouldMoveAnAssignedTicketToAnotherTeamWaitsForReview() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var otherTeam = new TestOrganizations(jdbc).createTeam("Other-");
		var assignee = memberOf(otherTeam);
		edit(supportSession, reference, Map.of("teamId", otherTeam.toString(), "assigneeId", assignee.toString()));
		closeMatch();
		model.script(answer(CLEAR_CUT));

		worker.processDue();

		assertThat(triage(reference).get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(reviewReasons(reference)).containsExactly("ASSIGNED_IN_OTHER_TEAM");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("QUESTION", "NORMAL", otherTeam.toString());
		assertThat(assignee(ticket)).isEqualTo(assignee.toString());
	}

	/// The analysis read a ticket nobody had taken, so only the check before the write can see the assignee.
	@Test
	void aTicketAssignedDuringTheAnalysisIsLeftForReviewWithItsAssignee() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var otherTeam = new TestOrganizations(jdbc).createTeam("Other-");
		var assignee = memberOf(otherTeam);
		edit(supportSession, reference, Map.of("teamId", otherTeam.toString()));
		closeMatch();
		model.script(after(() -> edit(supportSession, reference, Map.of("assigneeId", assignee.toString())),
				answer(CLEAR_CUT)));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("AWAITING_REVIEW");
		assertThat(triage.get("outcome").isNull()).isTrue();
		assertThat(reviewReasons(reference)).containsExactly("ASSIGNED_IN_OTHER_TEAM");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("QUESTION", "NORMAL", otherTeam.toString());
		assertThat(assignee(ticket)).isEqualTo(assignee.toString());
	}

	/// A person chose the team, so nobody is asked to review a proposal that approving could only refuse.
	@Test
	void aTicketMovedToAnotherTeamAndAssignedDuringTheAnalysisIsOverriddenAndNotLeftForReview() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var otherTeam = new TestOrganizations(jdbc).createTeam("Other-");
		var assignee = memberOf(otherTeam);
		closeMatch();
		model.script(after(() -> edit(supportSession, reference,
				Map.of("teamId", otherTeam.toString(), "assigneeId", assignee.toString())), answer(CLEAR_CUT)));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("outcome").asString()).isEqualTo("OVERRIDDEN");
		assertThat(triage.get("proposal").get("reviewReasons").isEmpty()).isTrue();
		assertThat(assignee(ticket(reference))).isEqualTo(assignee.toString());
	}

	/// The assignee the analysis read is gone by the write, so the move removes nobody.
	@Test
	void aTicketUnassignedDuringTheAnalysisIsApplied() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var otherTeam = new TestOrganizations(jdbc).createTeam("Other-");
		edit(supportSession, reference,
				Map.of("teamId", otherTeam.toString(), "assigneeId", memberOf(otherTeam).toString()));
		closeMatch();
		var unassigned = new HashMap<String, @Nullable String>();
		unassigned.put("assigneeId", null);
		model.script(after(() -> edit(supportSession, reference, unassigned), answer(CLEAR_CUT)));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		assertThat(triage.get("proposal").get("reviewReasons").isEmpty()).isTrue();
		assertThat(values(ticket(reference))).containsExactly("BUG", "LOW", teamId.toString());
	}

	@Test
	void anAssignedTicketWhoseProposalKeepsItsTeamIsAppliedAndKeepsItsAssignee() {
		var reference = raise(TITLE, DESCRIPTION, "QUESTION");
		var assignee = memberOf(teamId);
		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "assigneeId", assignee.toString()));
		closeMatch();
		model.script(answer(CLEAR_CUT));

		worker.processDue();

		assertThat(triage(reference).get("outcome").asString()).isEqualTo("APPLIED_AUTOMATICALLY");
		var ticket = ticket(reference);
		assertThat(values(ticket)).containsExactly("BUG", "LOW", teamId.toString());
		assertThat(assignee(ticket)).isEqualTo(assignee.toString());
	}

	/// A support account in the team, whom a ticket of that team can be assigned to.
	private UUID memberOf(UUID team) {
		var member = users.create(Role.SUPPORT);
		new TestOrganizations(jdbc).moveSupport(member.id(), team);
		return member.id();
	}

	private static @Nullable String assignee(JsonNode ticket) {
		var assignee = ticket.get("summary").get("assignee");
		return assignee.isNull() ? null : assignee.get("id").asString();
	}

	/// A close match in the knowledge base, without which every proposal waits for review.
	private void closeMatch() {
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
	}

	private List<String> reviewReasons(String reference) {
		return triage(reference).get("proposal").get("reviewReasons").valueStream().map(JsonNode::asString).toList();
	}

	/// The ticket's category, priority and team id.
	private static List<String> values(JsonNode ticket) {
		var summary = ticket.get("summary");
		return Arrays.asList(summary.get("category").asString(null), summary.get("priority").asString(),
				summary.get("team").isNull() ? null : summary.get("team").get("id").asString());
	}

}
