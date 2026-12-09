package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.nio.file.Files;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.yaml.snakeyaml.Yaml;

import app.retrofit.chat.ChatEvalConfiguration;

/// The fallback of the alias `triage` in LiteLLM's real `config.yaml` (triage ADR 0006): Haiku with a cache marker on
/// the system message, under an alias of its own, that no evaluation needs a key for, so the gate keeps its one secret
/// (chat ADR 0025).
class TriageFallbackTests {

	@Test
	void theFallbackIsHaikuWithACacheMarkerOnTheSystemMessage() throws IOException {
		var fallback = entry("triage-anthropic");

		assertThat(parameters(fallback)).containsEntry("model", "anthropic/claude-haiku-5-5")
				.containsEntry("api_key", "os.environ/ANTHROPIC_API_KEY")
				.containsEntry("cache_control_injection_points", List.of(Map.of("location", "message", "role", "system")));
	}

	/// The guardrail masks personal data before a request reaches a provider, so a fallback without it would send the
	/// second provider what the first never saw (chat ADR 0017); the access group lets the app's key reach the alias.
	@Test
	void theFallbackHasTheGuardrailTheDropParamsAndTheAccessGroupOfTriage() throws IOException {
		var triage = entry("triage");
		var fallback = entry("triage-anthropic");

		assertThat(parameters(fallback).get("guardrails")).isEqualTo(parameters(triage).get("guardrails"))
				.isEqualTo(List.of("personal-data"));
		assertThat(parameters(fallback).get("additional_drop_params"))
				.isEqualTo(parameters(triage).get("additional_drop_params"))
				.isEqualTo(List.of("user"));
		assertThat(fallback.get("model_info")).isEqualTo(triage.get("model_info"))
				.isEqualTo(Map.of("access_groups", List.of("app")));
	}

	/// The evaluations hand LiteLLM the keys of the aliases they call and fail the run on a missing one, and the gate
	/// has `GEMINI_API_KEY` alone. A fallback alias is no alias they call, and LiteLLM starts without its key, as it
	/// does for `chat-anthropic`.
	@Test
	void theKeysTheTriageEvaluationNeedsAreGeminisAloneWithTheDefaultJudge() throws IOException {
		var config = Files.readString(ChatEvalConfiguration.LITELLM_CONFIG);

		var keys = ChatEvalConfiguration.providerKeys(config, List.of("triage", "embedding", "judge-gemini"),
				variable -> "key");

		assertThat(keys).containsOnlyKeys("GEMINI_API_KEY");
	}

	@Test
	void theFallbackReadsItsKeyFromTheEnvironmentAsTheChatsAnthropicAliasDoes() throws IOException {
		var config = Files.readString(ChatEvalConfiguration.LITELLM_CONFIG);

		assertThat(ChatEvalConfiguration.providerKeys(config, List.of("triage-anthropic"), variable -> "key"))
				.isEqualTo(ChatEvalConfiguration.providerKeys(config, List.of("chat-anthropic"), variable -> "key"))
				.containsOnlyKeys("ANTHROPIC_API_KEY");
	}

	/// The evaluation holds the model that answered to the models the file names for the alias, and for its fallbacks.
	@Test
	void theEvaluationAcceptsHaikuAndGeminiForTriageAndNoOtherModel() throws IOException {
		var config = Files.readString(ChatEvalConfiguration.LITELLM_CONFIG);

		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(config, "triage",
				List.of("gemini/gemini-3.5-flash-lite", "anthropic/claude-haiku-5-5"))).isNull();
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(config, "triage",
				List.of("gemini/gemini-3.8-flash", "anthropic/claude-sonnet-5-5"))).startsWith(
						"triage was answered by gemini/gemini-3.8-flash, anthropic/claude-sonnet-5-5;");
	}

	@SuppressWarnings("unchecked")
	private static Map<String, Object> entry(String alias) throws IOException {
		var config = (Map<String, Object>) new Yaml().load(Files.readString(ChatEvalConfiguration.LITELLM_CONFIG));
		return ((List<Map<String, Object>>) config.get("model_list")).stream()
			.filter(model -> alias.equals(model.get("model_name")))
			.findFirst()
			.orElseThrow();
	}

	@SuppressWarnings("unchecked")
	private static Map<String, Object> parameters(Map<String, Object> entry) {
		return (Map<String, Object>) entry.get("litellm_params");
	}

}
