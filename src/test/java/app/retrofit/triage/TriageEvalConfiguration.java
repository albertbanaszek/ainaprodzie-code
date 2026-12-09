package app.retrofit.triage;

import java.io.IOException;
import java.nio.file.Files;
import java.time.Duration;
import java.util.List;
import java.util.stream.Stream;

import org.springframework.ai.chat.client.ChatClient;
import org.springframework.ai.openai.OpenAiChatOptions;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Import;
import org.springframework.test.context.DynamicPropertyRegistrar;
import org.testcontainers.containers.GenericContainer;
import org.testcontainers.containers.Network;
import org.testcontainers.utility.MountableFile;

import app.retrofit.chat.AnsweringModelRecorder;
import app.retrofit.chat.ChatEvalConfiguration;
import app.retrofit.chat.ChatEvalConfiguration.ModelRequestRecorder;
import app.retrofit.chat.JudgeCalls;
import app.retrofit.personaldata.PresidioContainers;

/// The context of triage's evaluations (triage ADR 0006, chat ADR 0003): LiteLLM and Presidio in Testcontainers as
/// the chat's evaluations start them, with the keys of the two aliases an analysis calls, triage's own and the
/// embedding alias its search embeds through, and of the alias that judges the rationales (`JUDGE_MODEL`, as for the
/// chat's judge), which must name another model than triage's.
///
/// It sets the environment variables `application.yml` reads, so every bean of the context finds the same LiteLLM and
/// Presidio. The scheduled worker is off: the evaluation runs the worker itself, one case at a time.
@TestConfiguration(proxyBeanMethods = false)
@Import({ AnsweringModelRecorder.Wiring.class, JudgeCalls.Wiring.class })
class TriageEvalConfiguration {

	/// LiteLLM's guardrail reaches Presidio by the names of `compose.yaml` on this network (chat ADR 0009).
	private final Network network = Network.newNetwork();

	@Bean
	GenericContainer<?> litellmContainer(@Value("${retrofit.triage.model}") String alias,
			@Value("${spring.ai.openai.embedding.model}") String embeddingAlias,
			@Value(ChatEvalConfiguration.JUDGE_MODEL) String judgeAlias, GenericContainer<?> presidioAnalyzerContainer,
			GenericContainer<?> presidioAnonymizerContainer) throws IOException {
		var container = ChatEvalConfiguration
				.litellm(MountableFile.forHostPath(ChatEvalConfiguration.LITELLM_CONFIG), network)
				.dependsOn(presidioAnalyzerContainer, presidioAnonymizerContainer)
				// A local model runs on the host, as in compose.yaml.
				.withExtraHost("host.docker.internal", "host-gateway");
		var config = Files.readString(ChatEvalConfiguration.LITELLM_CONFIG);
		requireAJudgeApartFromTriage(config, alias, judgeAlias);
		ChatEvalConfiguration.providerKeys(config, List.of(alias, embeddingAlias, judgeAlias), System::getenv)
				.forEach(container::withEnv);
		return container;
	}

	/// Fails the run when an entry of the judge's alias in LiteLLM's `config.yaml` names the model that an entry of
	/// triage's alias names: a model that grades its own rationales repeats its own misreadings, and the calibration
	/// would then measure how well it agrees with itself. A model is the name after the provider's prefix, so
	/// `gemini/gemini-3.5-flash-lite` and `vertex_ai/gemini-3.5-flash-lite` are one.
	static void requireAJudgeApartFromTriage(String config, String triageAlias, String judgeAlias) {
		var triageModels = ChatEvalConfiguration.providerModels(config, triageAlias);
		var judgeModels = ChatEvalConfiguration.providerModels(config, judgeAlias);
		var same = Stream.concat(sharedWith(judgeModels, triageModels), sharedWith(triageModels, judgeModels))
				.distinct()
				.toList();
		if (!same.isEmpty()) {
			throw new IllegalStateException("The judge of rationales must run on another model than triage, and "
					+ judgeAlias + " and " + triageAlias + " name the same one in litellm/config.yaml: "
					+ String.join(", ", same) + ". Set JUDGE_MODEL or TRIAGE_MODEL to an alias of another model.");
		}
	}

	/// Those of `providerModels` that are the model of one of `others`.
	private static Stream<String> sharedWith(List<String> providerModels, List<String> others) {
		return providerModels.stream()
				.filter(providerModel -> others.stream().anyMatch(other -> model(other).equals(model(providerModel))));
	}

	private static String model(String providerModel) {
		return providerModel.substring(providerModel.indexOf('/') + 1);
	}

	/// The judge on its own alias (chat ADR 0003), which the app's key cannot reach (chat ADR 0002).
	@Bean
	RationaleJudge rationaleJudge(ChatClient.Builder builder,
			@Value(ChatEvalConfiguration.JUDGE_MODEL) String judgeAlias, JudgeCalls calls) {
		return new RationaleJudge(builder.clone().defaultOptions(OpenAiChatOptions.builder().model(judgeAlias)),
				calls);
	}

	/// The delay between two calls of the judge keeps a rate-limited key from failing on HTTP 429 (chat ADR 0003).
	@Bean
	RationaleJudgeCalibration rationaleJudgeCalibration(RationaleJudge judge,
			@Value("${retrofit.eval.delay:4s}") Duration delay) {
		return new RationaleJudgeCalibration(judge, delay);
	}

	/// What triage's model read for each ticket, which is what the judge checks its rationale against.
	@Bean
	ModelRequestRecorder modelRequestRecorder() {
		return new ModelRequestRecorder();
	}

	@Bean
	GenericContainer<?> presidioAnalyzerContainer() {
		return PresidioContainers.analyzer(network);
	}

	@Bean
	GenericContainer<?> presidioAnonymizerContainer() {
		return PresidioContainers.anonymizer(network);
	}

	@Bean
	DynamicPropertyRegistrar evalProperties(GenericContainer<?> litellmContainer,
			GenericContainer<?> presidioAnalyzerContainer, GenericContainer<?> presidioAnonymizerContainer) {
		return registry -> {
			registry.add("LITELLM_URL", () -> ChatEvalConfiguration.litellmUrl(litellmContainer));
			registry.add("LITELLM_KEY", () -> ChatEvalConfiguration.MASTER_KEY);
			registry.add("PRESIDIO_ANALYZER_URL", () -> PresidioContainers.url(presidioAnalyzerContainer));
			registry.add("PRESIDIO_ANONYMIZER_URL", () -> PresidioContainers.url(presidioAnonymizerContainer));
			// "Retrofit Triage" of the dev seed.
			registry.add("TRIAGE_ACCOUNT_ID", () -> "00000000-0000-0000-0000-00000000a0a1");
			registry.add("retrofit.triage.worker.enabled", () -> "false");
			// No case reviews a proposal, so nothing is sent to Phoenix; its URL has no default without a profile.
			registry.add("PHOENIX_URL", () -> "unused");
		};
	}

}
