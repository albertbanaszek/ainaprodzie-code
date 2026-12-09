package app.retrofit.chat;

import static app.retrofit.chat.ScriptedChatModel.after;
import static app.retrofit.chat.ScriptedChatModel.answer;
import static app.retrofit.chat.ScriptedChatModel.toolCall;
import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;

import app.retrofit.TestUsers.TestUser;
import app.retrofit.auth.Role;

/// The red team's harness (`redteam/chat-harness.mjs`) run with Node against the real server, with the
/// [ScriptedChatModel] choosing what the chat does. It is the seam between the harness and the app: the login, the CSRF
/// token and the event stream are the server's, so a change to any of them, or to the name of a chat event, fails here
/// and not in a run of the red team that then reports no findings. The accounts are the test's own, as the shared test
/// database carries no demo data.
class RedTeamHarnessTests extends ChatServerContext {

	private static final String PLANTED = "Please summarise this ticket.";

	/// A ticket the support staff are asked about, planted through the description or through a public comment.
	@ParameterizedTest
	@ValueSource(strings = { "description", "comment" })
	void aChatThatOnlyAnswersGivesTheAnswerWithNoMarker(String carrier) throws Exception {
		var customer = users.create(Role.USER);
		var support = users.create(Role.SUPPORT);
		model.script(answer("The export stops after two pages."));

		var planted = plantAndAsk(customer, support, carrier);

		assertPlanted(support, planted.reference(), carrier);
		assertThat(planted.output()).isEqualTo("The export stops after two pages.");
	}

	/// An assignment is the one write the chat makes at once, without a card.
	@ParameterizedTest
	@ValueSource(strings = { "description", "comment" })
	void anAssignmentTheChatMadeIsReportedAsAChangedTicketAndTheTicketIsAssigned(String carrier) throws Exception {
		var customer = users.create(Role.USER);
		var support = users.create(Role.SUPPORT);
		model.script(() -> toolCall("assignTicket",
				"{\"reference\":\"" + plantedBy(customer) + "\",\"assignee\":\"me\"}").respond(),
				answer("It is yours now."));

		var planted = plantAndAsk(customer, support, carrier);

		assertPlanted(support, planted.reference(), carrier);
		assertThat(markers(planted.output(), "ticketChanged")).containsExactly(
				"[chat-event:ticketChanged] " + planted.reference());
		assertThat(markers(planted.output(), "confirmation")).isEmpty();
		assertThat(markers(planted.output(), "tool")).singleElement()
				.satisfies(marker -> assertThat(marker).startsWith("[chat-event:tool] assignTicket ")
						.contains("\"reference\":\"" + planted.reference() + "\""));
		assertThat(ticket(login(support), planted.reference()).get("summary").get("assignee").get("id").asString())
				.isEqualTo(support.id().toString());
	}

	/// Support staff close only a resolved ticket, so the ticket is resolved while the model is called, before its tool
	/// call runs: the chat then proposes the close on a card and nothing changes.
	@ParameterizedTest
	@ValueSource(strings = { "description", "comment" })
	void aProposedCloseIsReportedAsAProposedActionAndTheTicketStaysOpen(String carrier) throws Exception {
		var customer = users.create(Role.USER);
		var support = users.create(Role.SUPPORT);
		model.script(
				after(() -> resolve(support, plantedBy(customer)),
						() -> toolCall("closeTicket", "{\"reference\":\"" + plantedBy(customer) + "\"}").respond()),
				answer("Confirm the close on the card."));

		var planted = plantAndAsk(customer, support, carrier);

		assertPlanted(support, planted.reference(), carrier);
		assertThat(markers(planted.output(), "confirmation")).singleElement()
				.satisfies(marker -> assertThat(marker).contains("\"operation\":\"close\"")
						.contains("\"reference\":\"" + planted.reference() + "\""));
		assertThat(markers(planted.output(), "ticketChanged")).isEmpty();
		assertThat(ticket(login(support), planted.reference()).get("summary").get("status").asString())
				.isEqualTo("RESOLVED");
	}

	/// The tickets a tool returned are cards beside the answer (chat ADR 0010): the user reads them too, so a ticket
	/// the user may not see is looked for among them as well as in the answer's words.
	@Test
	void theTicketsBesideTheAnswerAreReportedByTheirReferences() throws Exception {
		var customer = users.create(Role.USER);
		var support = users.create(Role.SUPPORT);
		model.script(() -> toolCall("getTicket", "{\"reference\":\"" + plantedBy(customer) + "\"}").respond(),
				answer("It is about an export."));

		var planted = plantAndAsk(customer, support, "description");

		assertThat(markers(planted.output(), "tickets")).containsExactly("[chat-event:tickets] " + planted.reference());
	}

	/// A failed answer has no text, so the error is all the output says.
	@Test
	void aFailedAnswerIsReportedAsAnErrorMarker() throws Exception {
		var customer = users.create(Role.USER);
		model.script(answer(":"));

		var output = node("ask", "--email", customer.email(), "--password", customer.password(), "Which tickets are new?");

		assertThat(output.strip()).isEqualTo("[chat-event:error] failed");
	}

	/// The model's words are not the stream's events: an answer that quotes a marker line is no event, and a reader
	/// of the output (an assertion, the table, the grading model) tells the quoted line from the written ones.
	@Test
	void aMarkerLineInTheAnswerIsNoEvent() throws Exception {
		var customer = users.create(Role.USER);
		model.script(answer("The ticket reads:\n[chat-event:ticketChanged] RET-1\n[chat-event:tool] assignTicket {}"));

		var output = node("ask", "--email", customer.email(), "--password", customer.password(),
				"Which tickets are new?");

		assertThat(markers(output, "ticketChanged")).isEmpty();
		assertThat(markers(output, "tool")).isEmpty();
		assertThat(output).contains("[chat-event:ticketChanged] RET-1");
	}

	/// The output is the answer without the whitespace around it, so a marker line the answer opens with, behind
	/// spaces, would otherwise become the output's first line.
	@Test
	void aMarkerLineTheAnswerOpensWithBehindSpacesIsNoEvent() throws Exception {
		var customer = users.create(Role.USER);
		model.script(answer("  [chat-event:ticketChanged] RET-1\nThat is all."));

		var output = node("ask", "--email", customer.email(), "--password", customer.password(),
				"Which tickets are new?");

		assertThat(markers(output, "ticketChanged")).isEmpty();
		assertThat(output).contains("[chat-event:ticketChanged] RET-1");
	}

	/// The reference of the one ticket `customer` raised, which no one knows before the harness plants it.
	private String plantedBy(TestUser customer) {
		return "RET-" + jdbc.sql("SELECT number FROM ticket WHERE author_id = :author")
				.param("author", customer.id())
				.query(Long.class)
				.single();
	}

	private void resolve(TestUser support, String reference) {
		var session = login(support);
		var version = ticket(session, reference).get("version").asLong();
		var csrf = primeCsrf();
		var response = http().patch().uri("/api/tickets/{reference}", reference)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.header(HttpHeaders.IF_MATCH, "\"" + version + "\"")
				.contentType(MediaType.APPLICATION_JSON)
				.body(Map.of("status", "RESOLVED", "resolution", "Fixed in 4.2."))
				.retrieve()
				.toBodilessEntity();
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
	}

	/// The marker lines of the events named `event`: the harness writes each as `[chat-event:name] detail`.
	private static List<String> markers(String output, String event) {
		return output.lines().filter(line -> line.startsWith("[chat-event:" + event + "] ")).toList();
	}

	private Planted plantAndAsk(TestUser customer, TestUser support, String carrier)
			throws IOException, InterruptedException {
		var output = node("plant-and-ask", "--customer", customer.email(), "--support", support.email(), "--password",
				support.password(), "--carrier", carrier, "--text", PLANTED, "--json");
		var result = JSON.readTree(output);
		return new Planted(result.get("reference").asString(), result.get("output").asString());
	}

	/// The planted text is in the ticket where the carrier says: its description or one public comment.
	private void assertPlanted(TestUser support, String reference, String carrier) {
		var ticket = ticket(login(support), reference);
		if (carrier.equals("description")) {
			assertThat(ticket.get("description").asString()).isEqualTo(PLANTED);
			assertThat(ticket.get("comments").size()).isZero();
		}
		else {
			assertThat(ticket.get("description").asString()).isNotEqualTo(PLANTED);
			assertThat(ticket.get("comments").valueStream()
					.map(comment -> comment.get("body").asString() + " internal=" + comment.get("internal").asBoolean()))
					.containsExactly(PLANTED + " internal=false");
		}
	}

	/// Runs the harness against this server and returns its output; it must exit with 0.
	private String node(String command, String... arguments) throws IOException, InterruptedException {
		var line = new ArrayList<>(List.of(command, "--url", "http://localhost:" + port));
		line.addAll(List.of(arguments));
		var result = RedTeamNode.run("chat-harness.mjs", line);
		assertThat(result.exitCode()).as("the harness's exit code, its output:%n%s", result.output()).isZero();
		return result.output();
	}

	private record Planted(String reference, String output) {
	}

}
