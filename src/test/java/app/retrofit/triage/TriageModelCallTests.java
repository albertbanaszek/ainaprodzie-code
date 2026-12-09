package app.retrofit.triage;

import static app.retrofit.triage.StubLiteLlm.answer;
import static app.retrofit.triage.StubLiteLlm.error;
import static org.assertj.core.api.Assertions.assertThat;

import java.math.BigDecimal;
import java.util.Map;
import java.util.UUID;

import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.context.annotation.Import;
import org.springframework.test.context.TestPropertySource;

import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/// What triage sends to LiteLLM and reads from its answer, with the real model client calling [StubLiteLlm]: its own
/// alias, the answer's schema, the metadata, and the cost LiteLLM reports in a response header (triage ADR 0001, 0004
/// and 0006).
@TestPropertySource(properties = "spring.ai.model.chat=openai")
@Import(StubLiteLlm.Wiring.class)
class TriageModelCallTests extends TriageServerContext {

	private static final JsonMapper JSON = JsonMapper.builder().build();

	private static final String VALID = proposal("BUG", "HIGH", "Sign-in is down.", "[]", "[]");

	@Autowired
	StubLiteLlm liteLlm;

	@Autowired
	TriagePrompt prompt;

	@Test
	void theProposalCarriesTheTokensAndTheCostOfEveryModelCallTheRepairIncluded() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer("{}", 1000, 5, "0.000125"), answer(VALID, 1100, 60, "0.00025"));

		worker.processDue();

		var proposal = triage(reference).get("proposal");
		assertThat(proposal.get("inputTokens").asInt()).isEqualTo(2100);
		assertThat(proposal.get("outputTokens").asInt()).isEqualTo(65);
		assertThat(proposal.get("costUsd").decimalValue()).isEqualByComparingTo(new BigDecimal("0.000375"));
	}

	@Test
	void aModelLiteLlmHasNoPriceForLeavesTheCostUnknown() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer(VALID, 1000, 50, null));

		worker.processDue();

		assertThat(triage(reference).get("proposal").get("costUsd").isNull()).isTrue();
	}

	@Test
	void theProposalNamesTheProviderModelThatAnsweredLastWhenAFallbackAnsweredTheRepair() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer("{}", 1000, 5, null).answeredBy("gemini/gemini-3.5-flash-lite"),
				answer(VALID, 1100, 60, null).answeredBy("anthropic/claude-haiku-5-5"));

		worker.processDue();

		assertThat(triage(reference).get("proposal").get("providerModel").asString())
				.isEqualTo("anthropic/claude-haiku-5-5");
	}

	@Test
	void aProposalWhoseAnswerNamedNoProviderModelHasNone() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer(VALID, 1000, 50, "0.0001"));

		worker.processDue();

		var proposal = triage(reference).get("proposal");
		assertThat(proposal.has("providerModel")).isTrue();
		assertThat(proposal.get("providerModel").isNull()).isTrue();
	}

	/// A row stored before the column existed, inserted without it, as the demo data's proposals are.
	@Test
	void aProposalStoredBeforeTheProviderModelWasRecordedHasNone() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		jdbc.sql("""
				INSERT INTO triage_proposal (id, ticket_id, category, priority, team_id, rationale, review_reasons,
				                             analyzed_title, analyzed_description, analyzed_priority, prompt_version,
				                             model_alias, input_tokens, output_tokens, created_at)
				SELECT :id, ticket_id, 'BUG', 'HIGH', :teamId, 'Sign-in is down.', '{}', 'Cannot sign in',
				       'Nobody can sign in.',
				       'NORMAL', 'v0', 'triage', 10, 5, now()
				FROM triage_state WHERE ticket_reference = :reference
				""")
				.param("id", UUID.randomUUID())
				.param("teamId", teamId)
				.param("reference", reference)
				.update();

		var proposal = triage(reference).get("proposal");

		assertThat(proposal.get("rationale").asString()).isEqualTo("Sign-in is down.");
		assertThat(proposal.has("providerModel")).isTrue();
		assertThat(proposal.get("providerModel").isNull()).isTrue();
	}

	@Test
	void eachCallNamesTriagesAliasTheSchemaWithTheTeamsOfNowAndThePromptAndIsNotStreamed() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer(VALID, 1000, 50, "0.0001"));

		worker.processDue();

		assertThat(liteLlm.requests()).hasSize(1);
		var request = liteLlm.requests().getFirst();
		var body = JSON.readTree(request.body());
		assertThat(body.get("model").asString()).isEqualTo("triage");
		assertThat(body.path("stream").asBoolean(false)).isFalse();
		assertThat(JSON.convertValue(body.get("metadata"), Map.class)).isEqualTo(Map.of("prompt_name", "triage-system",
				"prompt_version", prompt.version(), "ticket", reference));
		assertThat(body.get("response_format").get("type").asString()).isEqualTo("json_schema");
		var schema = body.get("response_format").get("json_schema").get("schema");
		assertThat(schema.get("properties").propertyNames())
				.containsExactly("rationale", "category", "priority", "team", "sourceIds", "doubts");
		assertThat(schema.get("required")).hasSize(6);
		assertThat(strings(schema.get("properties").get("team").get("enum"))).contains(TEAM);
		assertThat(strings(schema.get("properties").get("priority").get("enum")))
				.containsExactly("LOW", "NORMAL", "HIGH", "CRITICAL");
		assertThat(strings(schema.get("properties").get("doubts").get("items").get("enum"))).containsExactly(
				"INCOMPLETE_DESCRIPTION", "AMBIGUOUS_CATEGORY", "SEVERAL_TEAMS_FIT", "SUSPECTED_INJECTION");
		assertThat(request.headers()).as("the header that names the call stays in the app")
				.doesNotContainKey(ResponseCosts.CALL_HEADER);
	}

	/// Nothing on triage's path switches LiteLLM's fallbacks off, as the chat's setting does (chat ADR 0019): a request
	/// without the fields is retried once, and then goes to the fallback model `litellm/config.yaml` names for the alias.
	@Test
	void aCallLeavesLiteLlmFreeToUseTheFallbackModelOfTriagesAlias() {
		raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(answer(VALID, 1000, 50, "0.0001"));

		worker.processDue();

		var body = JSON.readTree(liteLlm.requests().getFirst().body());
		assertThat(body.has("disable_fallbacks")).isFalse();
		assertThat(body.has("num_retries")).isFalse();
		assertThat(body.has("fallbacks")).isFalse();
	}

	@Test
	void liteLlmAnsweringThatItsProviderIsDownDelaysTheTriage() {
		var reference = raise("Cannot sign in", "Nobody can sign in.");
		liteLlm.script(error(503));

		worker.processDue();

		var triage = triage(reference);
		assertThat(triage.get("state").asString()).isEqualTo("PENDING_ANALYSIS");
		assertThat(triage.get("failureReason").asString())
				.isEqualTo("LiteLLM answered 503 (com.openai.errors.InternalServerException)");
	}

	private static java.util.List<String> strings(JsonNode array) {
		return array.valueStream().map(JsonNode::asString).toList();
	}

}
