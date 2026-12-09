package app.retrofit.chat;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatIllegalStateException;
import static org.assertj.core.api.Assertions.entry;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

/// The evaluations hand LiteLLM the keys of the aliases they call, the chat's among them, so they run on whichever
/// provider a participant brings (chat ADR 0003).
class ChatEvalConfigurationTests {

	private static final String CONFIG = """
			model_list:
			  - model_name: chat-gemini
			    litellm_params:
			      model: gemini/gemini-3.5-flash-lite
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: chat-anthropic
			    litellm_params:
			      model: anthropic/claude-haiku-5-5
			      api_key: os.environ/ANTHROPIC_API_KEY
			  - model_name: chat-local
			    litellm_params:
			      model: ollama_chat/qwen3:8b
			      api_base: http://host.docker.internal:11434
			  - model_name: chat-bedrock
			    litellm_params:
			      model: bedrock/anthropic.claude-haiku-5-5
			      aws_access_key_id: os.environ/AWS_ACCESS_KEY_ID
			      aws_secret_access_key: os.environ/AWS_SECRET_ACCESS_KEY
			  - model_name: chat-bedrock
			    litellm_params:
			      model: bedrock/anthropic.claude-haiku-5-5
			      aws_access_key_id: os.environ/AWS_ACCESS_KEY_ID
			      aws_secret_access_key: os.environ/AWS_SECRET_ACCESS_KEY
			      aws_session_token: os.environ/AWS_SESSION_TOKEN
			  - model_name: embedding
			    litellm_params:
			      model: gemini/gemini-embedding-2
			      api_key: os.environ/GEMINI_API_KEY
			      dimensions: 768
			  - model_name: judge-gemini
			    litellm_params:
			      model: gemini/gemini-3.8-flash
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: judge-gemini
			    litellm_params:
			      model: gemini/gemini-3.5-flash
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: judge-anthropic
			    litellm_params:
			      model: anthropic/claude-sonnet-5-5
			      api_key: os.environ/ANTHROPIC_API_KEY
			  - model_name: triage
			    litellm_params:
			      model: gemini/gemini-3.5-flash-lite
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: triage-anthropic
			    litellm_params:
			      model: anthropic/claude-haiku-5-5
			      api_key: os.environ/ANTHROPIC_API_KEY
			router_settings:
			  fallbacks:
			    - chat-gemini: ['chat-bedrock']
			    - triage: ['triage-anthropic']
			""";

	@Test
	void anAliasNeedsTheVariableItsEntryReadsTheKeyFrom() {
		assertThat(ChatEvalConfiguration.providerKeyVariables(CONFIG, "chat-gemini")).containsExactly("GEMINI_API_KEY");
		assertThat(ChatEvalConfiguration.providerKeyVariables(CONFIG, "chat-anthropic"))
				.containsExactly("ANTHROPIC_API_KEY");
	}

	@Test
	void anAliasNeedsEveryVariableOfEveryEntry() {
		assertThat(ChatEvalConfiguration.providerKeyVariables(CONFIG, "chat-bedrock"))
				.containsExactly("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN");
	}

	@Test
	void anAliasAnsweredByTheModelItsEntryNamesHasNothingToReport() {
		assertThat(ChatEvalConfiguration.foreignAnswer(CONFIG, "chat-gemini", List.of("gemini/gemini-3.5-flash-lite")))
				.isNull();
	}

	@Test
	void anAliasAnsweredByAModelItsEntryDoesNotNameIsReportedWithBothNames() {
		assertThat(ChatEvalConfiguration.foreignAnswer(CONFIG, "chat-gemini", List.of("anthropic/claude-haiku-5-5")))
				.isEqualTo("chat-gemini was answered by anthropic/claude-haiku-5-5; litellm/config.yaml names "
						+ "gemini/gemini-3.5-flash-lite for it");
	}

	@Test
	void anAliasWithTwoEntriesAnsweredByBothHasNothingToReport() {
		assertThat(ChatEvalConfiguration.foreignAnswer(CONFIG, "judge-gemini",
				List.of("gemini/gemini-3.8-flash", "gemini/gemini-3.5-flash"))).isNull();
	}

	@Test
	void anAliasAnsweredByTheModelOfItsFallbackHasNothingToReportWhereFallbacksAreAllowed() {
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(CONFIG, "triage",
				List.of("gemini/gemini-3.5-flash-lite", "anthropic/claude-haiku-5-5"))).isNull();
	}

	@Test
	void aModelThatIsNeitherTheAliasNorItsFallbackIsReportedWithBothNamesEvenWhereFallbacksAreAllowed() {
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(CONFIG, "triage",
				List.of("anthropic/claude-sonnet-5-5")))
				.isEqualTo("triage was answered by anthropic/claude-sonnet-5-5; litellm/config.yaml names "
						+ "gemini/gemini-3.5-flash-lite for it and anthropic/claude-haiku-5-5 for its fallbacks");
	}

	@Test
	void anAliasWithoutAFallbackAnsweredByAnotherAliasesModelIsReportedWhereFallbacksAreAllowed() {
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(CONFIG, "judge-gemini",
				List.of("anthropic/claude-haiku-5-5")))
				.isEqualTo("judge-gemini was answered by anthropic/claude-haiku-5-5; litellm/config.yaml names "
						+ "gemini/gemini-3.8-flash, gemini/gemini-3.5-flash for it and nothing for its fallbacks");
	}

	@Test
	void theFallbackOfAnotherAliasIsNoFallbackOfThisOne() {
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(CONFIG, "triage",
				List.of("bedrock/anthropic.claude-haiku-5-5")))
				.isEqualTo("triage was answered by bedrock/anthropic.claude-haiku-5-5; litellm/config.yaml names "
						+ "gemini/gemini-3.5-flash-lite for it and anthropic/claude-haiku-5-5 for its fallbacks");
		assertThat(ChatEvalConfiguration.foreignAnswerAllowingFallbacks(CONFIG, "chat-gemini",
				List.of("bedrock/anthropic.claude-haiku-5-5"))).isNull();
	}

	@Test
	void totalsAddUpAndSayHowManyInputTokensWereReadFromTheCacheAndWrittenToIt() {
		var total = new ChatEvalConfiguration.ModelRequestRecorder.Totals(2, 1000, 600, 100, 50)
				.plus(new ChatEvalConfiguration.ModelRequestRecorder.Totals(1, 500, 400, 0, 20));

		assertThat(total).hasToString(
				"3 requests, 1500 input tokens of which 1000 read from the cache, 100 written to it, 70 output tokens");
	}

	@Test
	void aLocalModelNeedsNoKey() {
		assertThat(ChatEvalConfiguration.providerKeyVariables(CONFIG, "chat-local")).isEmpty();
	}

	@Test
	void theRunGetsTheKeysOfEveryAliasItCalls() {
		var environment = Map.of("ANTHROPIC_API_KEY", "anthropic-key", "GEMINI_API_KEY", "gemini-key");

		assertThat(ChatEvalConfiguration.providerKeys(CONFIG, List.of("chat-anthropic", "embedding"), environment::get))
				.containsExactly(entry("ANTHROPIC_API_KEY", "anthropic-key"), entry("GEMINI_API_KEY", "gemini-key"));
	}

	@Test
	void aMissingKeyOfAnotherAliasThanTheChatsFailsTheRunNamingTheKeyAndTheAlias() {
		var environment = Map.of("ANTHROPIC_API_KEY", "anthropic-key");

		assertThatIllegalStateException()
				.isThrownBy(() -> ChatEvalConfiguration.providerKeys(CONFIG, List.of("chat-anthropic", "embedding"),
						environment::get))
				.withMessageContaining("GEMINI_API_KEY")
				.withMessageContaining("embedding");
	}

	@Test
	void anAliasTheConfigDoesNotListFailsTheRunNamingIt() {
		assertThatIllegalStateException()
				.isThrownBy(() -> ChatEvalConfiguration.providerKeyVariables(CONFIG, "chat-openai"))
				.withMessageContaining("chat-openai");
	}

	@Test
	void aConfigWithEveryModelCommentedOutFailsTheRunNamingTheAlias() {
		assertThatIllegalStateException()
				.isThrownBy(() -> ChatEvalConfiguration.providerKeyVariables("model_list:\n", "chat-gemini"))
				.withMessageContaining("chat-gemini");
	}

}
