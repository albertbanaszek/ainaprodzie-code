package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.time.Duration;
import java.util.Map;
import java.util.UUID;

import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.http.HttpStatus;

import app.retrofit.TestOrganizations;
import app.retrofit.knowledge.Visibility;
import app.retrofit.ticket.EntityTags;
import app.retrofit.ticket.TicketChanges;
import app.retrofit.ticket.TicketChanges.Field;
import app.retrofit.ticket.TicketCommands;
import tools.jackson.databind.JsonNode;

/// A shadow proposal is shown beside what a person first decided (triage ADR 0010): the category, priority and team
/// the ticket had right after a person first gave it a team, read from the ticket's audit history.
class TriageShadowComparisonTests extends TriageServerContext {

	private static final String TITLE = "Typo in the daily reminder email";

	private static final String DESCRIPTION = "The reminder says \"You have 3 task due today\".";

	/// What the script proposes: nothing a person below picks.
	private static final String PROPOSED = proposal("BUG", "LOW", "A wording error that blocks nobody.",
			"[\"notifications\"]", "[]");

	@Autowired
	TicketCommands commands;

	@Test
	void onceSupportStaffGiveAShadowTicketATeamAndAPriorityTheEndpointReturnsTheProposalAndThePersonsValues() {
		var reference = shadowTicket("QUESTION");
		assertThat(triage(reference).get("proposal").isNull()).as("before the comparison").isTrue();
		assertThat(triage(reference).get("personsValues").isNull()).isTrue();

		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "priority", "HIGH"));

		var triage = triage(reference);
		assertThat(triage.get("shadowProposal").asBoolean()).isTrue();
		var proposal = triage.get("proposal");
		assertThat(proposal.get("category").asString()).isEqualTo("BUG");
		assertThat(proposal.get("priority").asString()).isEqualTo("LOW");
		assertThat(proposal.get("team").get("name").asString()).isEqualTo(TEAM);
		assertThat(proposal.get("rationale").asString()).isEqualTo("A wording error that blocks nobody.");
		assertThat(proposal.get("sources")).isNotEmpty();
		var person = triage.get("personsValues");
		assertThat(person.get("category").asString()).as("the customer's own").isEqualTo("QUESTION");
		assertThat(person.get("priority").asString()).isEqualTo("HIGH");
		assertThat(person.get("team").asString()).isEqualTo(TEAM);
	}

	@Test
	void aLaterChangeOfTheTicketLeavesThePersonsValuesAsTheyWereAtTheComparison() {
		var reference = shadowTicket("QUESTION");
		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "priority", "HIGH"));
		clock.shift(Duration.ofMinutes(5));

		edit(supportSession, reference, Map.of("priority", "CRITICAL", "category", "BUG"));
		clock.shift(Duration.ofMinutes(5));
		edit(supportSession, reference, Map.of("priority", "LOW"));

		var person = triage(reference).get("personsValues");
		assertThat(person.get("category").asString()).isEqualTo("QUESTION");
		assertThat(person.get("priority").asString()).isEqualTo("HIGH");
		assertThat(person.get("team").asString()).isEqualTo(TEAM);
		assertThat(ticket(reference).get("summary").get("priority").asString()).as("the ticket moved").isEqualTo("LOW");
	}

	/// The chat writes as the signed-in user (chat ADR 0011), through [TicketCommands#assign], so its entry is the
	/// member's own.
	@Test
	void aTeamGivenThroughTheChatComparesButOneGivenByTheTriageAccountDoesNot() {
		var reference = shadowTicket("QUESTION");
		var tail = new TestOrganizations(jdbc).createTeam("Tail ");
		var other = jdbc.sql("SELECT name FROM team WHERE id = :id").param("id", tail).query(String.class).single();

		commands.update(properties.accountId(), reference, onlyTeam(teamId), etag(reference));
		assertThat(triage(reference).get("proposal").isNull()).as("the triage account is not a person").isTrue();
		assertThat(triage(reference).get("personsValues").isNull()).isTrue();

		clock.shift(Duration.ofMinutes(1));
		commands.assign(support.id(), reference, new Field.Present<>(tail), new Field.Absent<>(), etag(reference));

		var triage = triage(reference);
		assertThat(triage.get("proposal").isNull()).isFalse();
		assertThat(triage.get("personsValues").get("team").asString()).isEqualTo(other);
	}

	@Test
	void aShadowTicketNobodyGaveATeamStillReturnsNoProposedValue() {
		var reference = shadowTicket("QUESTION");

		edit(supportSession, reference, Map.of("priority", "HIGH"));

		var triage = triage(reference);
		assertThat(triage.get("shadowProposal").asBoolean()).isTrue();
		assertThat(triage.get("proposal").isNull()).isTrue();
		assertThat(triage.get("personsValues").isNull()).isTrue();
		assertThat(triage.toString()).doesNotContain("A wording error that blocks nobody.");
	}

	@Test
	void aCustomerSeesNothingOfAComparedShadowProposal() {
		var reference = shadowTicket("QUESTION");
		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "priority", "HIGH"));

		var response = triage(customerSession, reference);

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
	}

	/// A ticket the customer left without a category has no category to set against the proposed one: the person's
	/// category is null, and null is no category the proposal could equal (triage ADR 0010).
	@Test
	void aCategoryThePersonLeftEmptyIsReturnedAsNullAndIsNotTheProposedOne() {
		var reference = shadowTicket(null);

		edit(supportSession, reference, Map.of("teamId", teamId.toString(), "priority", "LOW"));

		var triage = triage(reference);
		assertThat(triage.get("personsValues").get("category").isNull()).isTrue();
		assertThat(triage.get("proposal").get("category").asString()).isEqualTo("BUG");
	}

	/// The comparison point may lie before the proposal (triage ADR 0010): the person sorts the ticket while the
	/// analysis runs.
	@Test
	void aPersonWhoSortedTheTicketWhileTheAnalysisRanIsComparedAsSoonAsTheProposalIsStored() {
		var shadow = raiseUnanalysed("QUESTION");
		model.script(after(() -> edit(supportSession, shadow, Map.of("teamId", teamId.toString(), "priority", "HIGH")),
				answer(PROPOSED)));

		worker.processDue();

		var triage = triage(shadow);
		assertThat(triage.get("proposal").get("priority").asString()).isEqualTo("LOW");
		assertThat(triage.get("personsValues").get("priority").asString()).isEqualTo("HIGH");
	}

	/// A shadow ticket whose proposal is stored: the customer's organization is put in shadow mode for it.
	private String shadowTicket(String category) {
		var reference = raiseUnanalysed(category);
		model.script(answer(PROPOSED));
		worker.processDue();
		return reference;
	}

	private String raiseUnanalysed(String category) {
		jdbc.sql("""
				UPDATE triage_mode SET mode = 'SHADOW'
				WHERE organization_id = (SELECT organization_id FROM app_user WHERE id = :id)
				""").param("id", customer.id()).update();
		var reference = raise(customerSession, TITLE, DESCRIPTION, category);
		knowledge.query(TITLE + "\n\n" + DESCRIPTION);
		knowledge.article("notifications", new Visibility.Public(), "Notifications and reminders", "Reminders",
				"Text.", 0.1f);
		return reference;
	}

	private static TicketChanges onlyTeam(UUID team) {
		return new TicketChanges(new Field.Absent<>(), new Field.Absent<>(), new Field.Absent<>(),
				new Field.Present<>(team), new Field.Absent<>(), new Field.Absent<>());
	}

	private String etag(String reference) {
		JsonNode ticket = ticket(reference);
		return EntityTags.format(ticket.get("version").asLong());
	}

}
