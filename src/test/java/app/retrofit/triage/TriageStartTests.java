package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.Map;

import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.transaction.support.TransactionTemplate;

import app.retrofit.ticket.TicketCommands;
import tools.jackson.databind.JsonNode;

/// A raised ticket's triage begins with it (triage ADR 0002), and only support staff read it.
class TriageStartTests extends TriageServerContext {

	@Autowired
	TicketCommands commands;

	@Autowired
	TransactionTemplate transactions;

	@Test
	void raisingATicketThroughTheFormStartsItsTriagePendingAnalysis() {
		var reference = raise("Export fails", "The CSV export stops at 500 rows.");

		var triage = triage(reference);

		assertThat(triage.get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(triage.get("failureReason").isNull()).isTrue();
		assertThat(triage.get("proposal").isNull()).isTrue();
	}

	/// The chat's ticket-raising tool raises through the same command as the form.
	@Test
	void raisingATicketThroughTheCommandTheChatCallsStartsItsTriageToo() {
		var raised = commands.create(customer.id(), "Export fails", "It stops at 500 rows.", null, null);

		assertThat(triage(raised.summary().reference()).get("state").asString()).isEqualTo("PENDING_ANALYSIS");
	}

	@Test
	void aRaiseThatIsRolledBackStartsNoTriage() {
		transactions.executeWithoutResult(status -> {
			commands.create(customer.id(), "Export fails", "It stops at 500 rows.", null, null);
			status.setRollbackOnly();
		});

		assertThat(jdbc.sql("SELECT count(*) FROM triage_state").query(Long.class).single()).isZero();
	}

	@Test
	void aCustomerGetsTheSame404ForTheTriageOfTheirOwnTicketAsForAnUnknownTicket() {
		var reference = raise("Export fails", "The CSV export stops at 500 rows.");

		var own = triage(customerSession, reference);
		var unknown = triage(supportSession, "RET-999999999");

		assertThat(own.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
		assertThat(own.getBody().get("type").asString()).isEqualTo("https://retrofit.app/problems/ticket/not-found");
		assertThat(own.getBody().get("detail").asString()).isEqualTo("There is no ticket " + reference + " you can see.");
		assertThat(unknown.getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
		assertThat(unknown.getBody().get("type").asString()).isEqualTo(own.getBody().get("type").asString());
	}

	@Test
	void aTicketRaisedBeforeTriageExistedHasNoTriage() {
		var reference = raise("Export fails", "The CSV export stops at 500 rows.");
		jdbc.sql("DELETE FROM triage_state WHERE ticket_reference = :reference").param("reference", reference).update();

		var triage = triage(reference);

		assertThat(triage.get("state").isNull()).isTrue();
		assertThat(triage.get("proposal").isNull()).isTrue();
	}

	/// The account is enabled, because the caller lookup refuses a disabled one, so its password hash is what keeps
	/// it from signing in: it matches no password.
	@Test
	void theTriageAccountCannotSignIn() {
		var csrf = primeCsrf();

		var response = http().post().uri("/api/auth/login")
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie())
				.contentType(MediaType.APPLICATION_JSON)
				.body(Map.of("email", "triage@retrofit.test", "password", "!"))
				.retrieve()
				.toEntity(JsonNode.class);

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.UNAUTHORIZED);
		assertThat(response.getBody().get("type").asString())
				.isEqualTo("https://retrofit.app/problems/auth/invalid-credentials");
	}

	@Test
	void withoutASessionTheTriageIsRefused() {
		assertThat(triage("none", raise("Export fails", "It stops.")).getStatusCode())
				.isEqualTo(HttpStatus.UNAUTHORIZED);
	}

}
