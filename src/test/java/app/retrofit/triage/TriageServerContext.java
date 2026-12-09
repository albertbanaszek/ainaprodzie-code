package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.HashMap;
import java.util.Map;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;
import org.springframework.security.crypto.password.PasswordEncoder;

import app.retrofit.RandomPortContext;
import app.retrofit.ShiftableClock;
import app.retrofit.TestOrganizations;
import app.retrofit.TestUsers;
import app.retrofit.TestUsers.TestUser;
import app.retrofit.auth.Role;
import app.retrofit.chat.ScriptedChatModel;
import app.retrofit.knowledge.TestKnowledge;
import app.retrofit.personaldata.StubPersonalDataMasker;
import app.retrofit.triage.TriageConfiguration.TriageProperties;
import tools.jackson.databind.JsonNode;

/// Triage's server suites: the real server, a customer who raises tickets over HTTP, the worker driven by the test,
/// and support staff who read the triage over HTTP. The model is the scripted one, the embeddings and Presidio are
/// the stubs, and time moves on the shiftable clock. It adds no annotation to [RandomPortContext], so the suites share
/// its application context.
abstract class TriageServerContext extends RandomPortContext {

	/// The team of the account every suite's triage runs as, which the proposals of these suites choose.
	static final String TEAM = "Triage Suite Team";

	/// Absent in the suite that runs the real model client.
	@Autowired(required = false)
	@Nullable ScriptedChatModel model;

	@Autowired
	TriageWorker worker;

	@Autowired
	TriageProperties properties;

	@Autowired
	ShiftableClock clock;

	@Autowired
	TestKnowledge knowledge;

	@Autowired
	StubPersonalDataMasker masker;

	@Autowired
	PasswordEncoder passwordEncoder;

	TestUsers users;

	TestUser customer;

	String customerSession;

	TestUser support;

	String supportSession;

	UUID teamId;

	/// The shared database holds the tickets other suites raised, whose triage is due too: a run of the worker would
	/// spend this suite's script on them.
	@BeforeEach
	void setUpTriage() {
		jdbc.sql("DELETE FROM triage_state").update();
		teamId = jdbc.sql("SELECT id FROM team WHERE name = :name").param("name", TEAM).query(UUID.class).optional()
				.orElseGet(() -> {
					var id = new TestOrganizations(jdbc).createTeam("unnamed");
					jdbc.sql("UPDATE team SET name = :name, description = 'Everything these suites raise.' WHERE id = :id")
							.param("name", TEAM).param("id", id).update();
					return id;
				});
		jdbc.sql("""
				INSERT INTO app_user (id, email, display_name, password_hash, roles, team_id, language, created_at,
				                      updated_at)
				VALUES (:id, 'triage@retrofit.test', 'Retrofit Triage', '{bcrypt}!', ARRAY['SUPPORT']::text[], :teamId,
				        'en', now(), now())
				ON CONFLICT (id) DO UPDATE SET enabled = true
				""").param("id", properties.accountId()).param("teamId", teamId).update();
		users = new TestUsers(jdbc, passwordEncoder);
		customer = users.create(Role.USER);
		customerSession = login(customer.email(), customer.password());
		inAutomaticMode(customer);
		support = users.create(Role.SUPPORT);
		supportSession = login(support.email(), support.password());
	}

	/// An organization nobody has set is in shadow (triage ADR 0009), where nothing is applied and nothing waits for
	/// review. Most suites test what a proposal does in automatic mode, so the customer's organization starts there.
	private void inAutomaticMode(TestUser user) {
		jdbc.sql("""
				INSERT INTO triage_mode (organization_id, mode, created_at, updated_at)
				SELECT organization_id, 'AUTOMATIC', now(), now() FROM app_user WHERE id = :id
				""").param("id", user.id()).update();
	}

	@AfterEach
	void restoreTheStubs() {
		clock.reset();
		masker.reset();
		knowledge.clear();
		if (model != null) {
			model.script();
		}
	}

	/// Raises a ticket as the customer through the form's endpoint, and returns its reference number.
	String raise(String title, String description, @Nullable String category) {
		return raise(customerSession, title, description, category);
	}

	/// Raises a ticket as the customer with this session.
	String raise(String session, String title, String description, @Nullable String category) {
		var body = new HashMap<String, String>();
		body.put("title", title);
		body.put("description", description);
		if (category != null) {
			body.put("category", category);
		}
		var csrf = primeCsrf();
		var response = http().post().uri("/api/tickets")
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.contentType(MediaType.APPLICATION_JSON)
				.body(body)
				.retrieve()
				.toEntity(JsonNode.class);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.CREATED);
		return response.getBody().get("summary").get("reference").asString();
	}

	String raise(String title, String description) {
		return raise(title, description, null);
	}

	/// `GET /api/tickets/{reference}/triage` as the session's user.
	ResponseEntity<JsonNode> triage(String session, String reference) {
		return http().get().uri("/api/tickets/{reference}/triage", reference)
				.header(HttpHeaders.COOKIE, "SESSION=" + session)
				.retrieve()
				.toEntity(JsonNode.class);
	}

	/// The ticket's triage as support staff read it.
	JsonNode triage(String reference) {
		var response = triage(supportSession, reference);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		return response.getBody();
	}

	/// `POST /api/tickets/{reference}/triage/{command}` as the session's user.
	ResponseEntity<JsonNode> review(String session, String reference, String command, Map<String, ?> body) {
		var csrf = primeCsrf();
		return http().post().uri("/api/tickets/{reference}/triage/{command}", reference, command)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.contentType(MediaType.APPLICATION_JSON)
				.body(body)
				.retrieve()
				.toEntity(JsonNode.class);
	}

	/// `PATCH /api/tickets/{reference}` as the session's user, against the version the ticket has now.
	void edit(String session, String reference, Map<String, ?> changes) {
		var csrf = primeCsrf();
		var response = http().patch().uri("/api/tickets/{reference}", reference)
				.header("X-XSRF-TOKEN", csrf.header())
				.header(HttpHeaders.COOKIE, csrf.cookie() + "; SESSION=" + session)
				.header(HttpHeaders.IF_MATCH, "\"" + ticket(reference).get("version").asLong() + "\"")
				.contentType(MediaType.APPLICATION_JSON)
				.body(changes)
				.retrieve()
				.toEntity(JsonNode.class);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
	}

	/// `GET /api/tickets/{reference}` as support staff.
	JsonNode ticket(String reference) {
		var response = http().get().uri("/api/tickets/{reference}", reference)
				.header(HttpHeaders.COOKIE, "SESSION=" + supportSession)
				.retrieve()
				.toEntity(JsonNode.class);
		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		return response.getBody();
	}

	/// An answer of the model that passes validation and proposes the suite's team, with these other fields.
	static String proposal(String category, String priority, String rationale, String sourceIds, String doubts) {
		return """
				{"rationale": "%s", "category": "%s", "priority": "%s", "team": "%s", "sourceIds": %s, "doubts": %s}"""
				.formatted(rationale, category, priority, TEAM, sourceIds, doubts);
	}

}
