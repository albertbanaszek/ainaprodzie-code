package app.retrofit.chat;

import java.io.IOException;
import java.math.BigDecimal;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Duration;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.function.Function;
import java.util.function.Supplier;
import java.util.stream.Stream;

import org.jspecify.annotations.Nullable;
import org.springframework.ai.chat.messages.ToolResponseMessage;
import org.springframework.ai.chat.model.ChatResponse;
import org.springframework.ai.chat.observation.ChatModelObservationContext;
import org.springframework.ai.chat.prompt.Prompt;
import org.springframework.ai.document.Document;
import org.springframework.ai.embedding.EmbeddingModel;
import org.springframework.ai.embedding.EmbeddingRequest;
import org.springframework.ai.embedding.EmbeddingResponse;
import org.springframework.ai.openai.OpenAiEmbeddingModel;
import org.springframework.ai.tool.observation.ToolCallingObservationContext;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Import;
import org.springframework.context.annotation.Primary;
import org.springframework.test.context.DynamicPropertyRegistrar;
import org.testcontainers.containers.GenericContainer;
import org.testcontainers.containers.Network;
import org.testcontainers.containers.wait.strategy.Wait;
import org.testcontainers.images.builder.Transferable;
import org.testcontainers.utility.DockerImageName;
import org.testcontainers.utility.MountableFile;
import org.yaml.snakeyaml.Yaml;

import app.retrofit.personaldata.PresidioContainers;
import io.micrometer.observation.Observation;
import io.micrometer.observation.ObservationHandler;
import io.opentelemetry.sdk.testing.exporter.InMemorySpanExporter;

/// The context of the chat's evaluations (chat ADR 0003): LiteLLM in Testcontainers with the image and the
/// `config.yaml` of `compose.yaml`, so an evaluation reaches the same alias, proxy and provider as the running app,
/// whatever stack happens to run locally.
///
/// Presidio's analyzer and anonymizer run with the images of `compose.yaml` too, for the app and for LiteLLM's
/// guardrail behind it (chat ADRs 0007 and 0017), and an in-memory exporter collects what would leave the app: being a
/// `SpanExporter` bean, it sits behind the real [MaskingSpanExporter] and Presidio, as the OTLP exporter does (chat ADR
/// 0007).
///
/// Public for triage's evaluation, which starts the same LiteLLM for its own aliases.
@TestConfiguration(proxyBeanMethods = false)
@Import({ AnsweringModelRecorder.Wiring.class, JudgeCalls.Wiring.class })
public class ChatEvalConfiguration {

	/// Keep in sync with the image in compose.yaml.
	static final String LITELLM_IMAGE = "ghcr.io/berriai/litellm:v1.108.8";

	public static final Path LITELLM_CONFIG = Path.of("litellm", "config.yaml");

	/// The tracing callback `config.yaml` loads from beside itself (chat ADR 0014), as `compose.yaml` mounts it. With no
	/// Phoenix here, its spans are dropped.
	private static final Path PHOENIX_CALLBACK = Path.of("litellm", "phoenix_callback.py");

	private static final String CONTAINER_PHOENIX_CALLBACK = "/app/phoenix_callback.py";

	private static final String ENVIRONMENT_REFERENCE = "os.environ/";

	public static final String MASTER_KEY = "sk-retrofit-eval";

	private static final int PORT = 4000;

	/// LiteLLM reaches Presidio by the names of `compose.yaml` on this network.
	private final Network network = Network.newNetwork();

	/// The alias of the judge (chat ADR 0003): `judge-gemini` unless `JUDGE_MODEL` names another alias of LiteLLM's
	/// `config.yaml`. It is a stronger model than the chat's, because a judge as weak as the model it grades misreads
	/// its criterion.
	public static final String JUDGE_MODEL = "${JUDGE_MODEL:judge-gemini}";

	/// The alias the evaluations ask, an alias of `config.yaml` the app may call. The running app takes its alias from
	/// the settings page; the evaluations store this one there before every case.
	static final String CHAT_MODEL = "${CHAT_MODEL:chat-gemini}";

	/// LiteLLM gets the keys of the alias the chat names (`CHAT_MODEL`), of the embedding alias the knowledge base
	/// searches through and of the judge's, so an evaluation runs on whichever providers they point at.
	@Bean
	GenericContainer<?> litellmContainer(@Value(CHAT_MODEL) String alias,
			@Value("${spring.ai.openai.embedding.model}") String embeddingAlias, @Value(JUDGE_MODEL) String judgeAlias,
			GenericContainer<?> presidioAnalyzerContainer, GenericContainer<?> presidioAnonymizerContainer)
			throws IOException {
		var container = litellm(MountableFile.forHostPath(LITELLM_CONFIG), network)
				.dependsOn(presidioAnalyzerContainer, presidioAnonymizerContainer)
				// A local model runs on the host, as in compose.yaml.
				.withExtraHost("host.docker.internal", "host-gateway");
		providerKeys(Files.readString(LITELLM_CONFIG), List.of(alias, embeddingAlias, judgeAlias), System::getenv)
				.forEach(container::withEnv);
		return container;
	}

	/// LiteLLM with `config`, the tracing callback, and what its guardrail needs on `network`
	/// ([PresidioContainers#guarding]).
	public static GenericContainer<?> litellm(Transferable config, Network network) {
		return PresidioContainers.guarding(new GenericContainer<>(DockerImageName.parse(LITELLM_IMAGE))
				.withCopyToContainer(config, "/app/config.yaml")
				.withCopyFileToContainer(MountableFile.forHostPath(PHOENIX_CALLBACK), CONTAINER_PHOENIX_CALLBACK)
				.withCommand("--config", "/app/config.yaml", "--port", String.valueOf(PORT))
				.withEnv("LITELLM_MASTER_KEY", MASTER_KEY)
				.withExposedPorts(PORT)
				.waitingFor(Wait.forHttp("/health/readiness").forStatusCode(200))
				.withStartupTimeout(Duration.ofMinutes(3)), network);
	}

	/// The provider keys of the aliases, by the environment variable each is read from. A missing key fails the run:
	/// skipping would report an evaluation nobody ran as green, and a key missing for the embedding alias alone would
	/// only show as a failed knowledge import in the log.
	public static Map<String, String> providerKeys(String config, List<String> aliases,
			Function<String, @Nullable String> environment) {
		var keys = new LinkedHashMap<String, String>();
		for (var model : aliases) {
			for (var variable : providerKeyVariables(config, model)) {
				var key = environment.apply(variable);
				if (key == null || key.isBlank()) {
					throw new IllegalStateException(variable + " is not set. The evaluations call the model " + model
							+ " through LiteLLM and need its provider key: export " + variable
							+ " and run them again.");
				}
				keys.put(variable, key);
			}
		}
		return keys;
	}

	/// The environment variables the alias's entries in LiteLLM's `config.yaml` read (`os.environ/...`), such as
	/// `api_key: os.environ/GEMINI_API_KEY`, or none for a model that needs no key, such as a local one. Every entry
	/// of the alias counts, because LiteLLM spreads the requests across them, and every parameter, because a provider
	/// such as Bedrock reads more than one.
	static List<String> providerKeyVariables(String config, String alias) {
		return parameters(config, alias).stream()
				.flatMap(parameters -> parameters.values().stream())
				.flatMap(value -> value instanceof String text && text.startsWith(ENVIRONMENT_REFERENCE)
						? Stream.of(text.substring(ENVIRONMENT_REFERENCE.length()))
						: Stream.empty())
				.distinct()
				.toList();
	}

	/// What a case reports when `alias` was answered by a provider model that none of its entries in LiteLLM's
	/// `config.yaml` names (`litellm_params.model`), or null when the entries name every model of `answeredBy`. The
	/// names are compared as the gateway and the file write them. Such a case fails for the reason a missing key
	/// fails the run: its report would describe a model nobody evaluated.
	public static @Nullable String foreignAnswer(String config, String alias, Collection<String> answeredBy) {
		var named = providerModels(config, alias);
		var foreign = answeredBy.stream().filter(model -> !named.contains(model)).distinct().toList();
		return foreign.isEmpty() ? null
				: alias + " was answered by " + String.join(", ", foreign) + "; litellm/config.yaml names "
						+ String.join(", ", named) + " for it";
	}

	/// What a run reports when `alias` was answered by a provider model that neither its own entries nor the entries of
	/// the aliases `router_settings.fallbacks` names for it name, or null. It is for an evaluation that leaves LiteLLM
	/// free to fall back, as triage's does (triage ADR 0006): the chat's evaluations switch fallbacks off, and hold
	/// every answer to the alias's own entries with [#foreignAnswer].
	public static @Nullable String foreignAnswerAllowingFallbacks(String config, String alias,
			Collection<String> answeredBy) {
		var own = providerModels(config, alias);
		var fallbacks = fallbackAliases(config, alias).stream()
				.flatMap(fallback -> providerModels(config, fallback).stream())
				.distinct()
				.toList();
		var foreign = answeredBy.stream()
				.filter(model -> !own.contains(model) && !fallbacks.contains(model))
				.distinct()
				.toList();
		return foreign.isEmpty() ? null
				: alias + " was answered by " + String.join(", ", foreign) + "; litellm/config.yaml names "
						+ String.join(", ", own) + " for it and "
						+ (fallbacks.isEmpty() ? "nothing" : String.join(", ", fallbacks)) + " for its fallbacks";
	}

	/// The aliases `router_settings.fallbacks` names for `alias`: a list of one-entry maps, alias to its fallbacks.
	private static List<String> fallbackAliases(String config, String alias) {
		@Nullable Object root = new Yaml().load(config);
		var router = root instanceof Map<?, ?> map ? map.get("router_settings") : null;
		var entries = router instanceof Map<?, ?> settings && settings.get("fallbacks") instanceof List<?> list ? list
				: List.of();
		return entries.stream()
				.flatMap(entry -> entry instanceof Map<?, ?> fallbacks && fallbacks.get(alias) instanceof List<?> names
						? names.stream()
						: Stream.empty())
				.map(String::valueOf)
				.toList();
	}

	/// The provider models the alias's entries in LiteLLM's `config.yaml` name (`litellm_params.model`), such as
	/// `gemini/gemini-3.8-flash`.
	public static List<String> providerModels(String config, String alias) {
		return parameters(config, alias).stream()
				.flatMap(parameters -> parameters.get("model") instanceof String model
						? Stream.of(model)
						: Stream.empty())
				.distinct()
				.toList();
	}

	/// The `litellm_params` of every entry of `alias`.
	private static List<Map<?, ?>> parameters(String config, String alias) {
		@Nullable Object root = new Yaml().load(config);
		var models = root instanceof Map<?, ?> map && map.get("model_list") instanceof List<?> list ? list : List.of();
		var entries = models.stream()
				.filter(model -> model instanceof Map<?, ?> entry && alias.equals(entry.get("model_name")))
				.map(model -> (Map<?, ?>) model)
				.toList();
		if (entries.isEmpty()) {
			throw new IllegalStateException("litellm/config.yaml has no model " + alias
					+ ". Uncomment its entry, or set CHAT_MODEL, JUDGE_MODEL or TRIAGE_MODEL to an alias it lists.");
		}
		return entries.stream()
				.<Map<?, ?>>flatMap(entry -> entry.get("litellm_params") instanceof Map<?, ?> parameters
						? Stream.of(parameters)
						: Stream.empty())
				.toList();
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
			registry.add("spring.ai.openai.base-url", () -> litellmUrl(litellmContainer));
			registry.add("spring.ai.openai.api-key", () -> MASTER_KEY);
			registry.add("retrofit.presidio.analyzer-url", () -> PresidioContainers.url(presidioAnalyzerContainer));
			registry.add("retrofit.presidio.anonymizer-url", () -> PresidioContainers.url(presidioAnonymizerContainer));
			// The cases raise tickets, whose triage would call the model beside them and spend on it.
			registry.add("retrofit.triage.account-id", () -> "00000000-0000-0000-0000-00000000a0a1");
			registry.add("retrofit.triage.worker.enabled", () -> "false");
			// No case reviews a proposal, so nothing is sent to Phoenix; its URL has no default without a profile.
			registry.add("retrofit.phoenix.url", () -> "unused");
		};
	}

	public static String litellmUrl(GenericContainer<?> litellm) {
		return url(litellm, PORT);
	}

	static String url(GenericContainer<?> container, int port) {
		return "http://" + container.getHost() + ":" + container.getMappedPort(port);
	}

	@Bean
	InMemorySpanExporter inMemorySpanExporter() {
		return InMemorySpanExporter.create();
	}

	@Bean
	ToolCallRecorder toolCallRecorder() {
		return new ToolCallRecorder();
	}

	@Bean
	ModelRequestRecorder modelRequestRecorder() {
		return new ModelRequestRecorder();
	}

	@Bean
	@Primary
	EmbeddingOutage embeddingOutage(OpenAiEmbeddingModel embeddingModel) {
		return new EmbeddingOutage(embeddingModel);
	}

	/// One tool call as the model asked for it, and what the tool answered.
	record ToolCall(String name, String arguments, @Nullable String result) {
	}

	/// Collects the tool calls of every question from Spring AI's tool calling observations.
	static final class ToolCallRecorder implements ObservationHandler<ToolCallingObservationContext> {

		private final List<ToolCall> calls = new CopyOnWriteArrayList<>();

		@Override
		public boolean supportsContext(Observation.Context context) {
			return context instanceof ToolCallingObservationContext;
		}

		@Override
		public void onStop(ToolCallingObservationContext context) {
			calls.add(new ToolCall(context.getToolDefinition().name(), context.getToolCallArguments(),
					context.getToolCallResult()));
		}

		List<ToolCall> calls() {
			return List.copyOf(calls);
		}

		void clear() {
			calls.clear();
		}

	}

	/// One model call as the app made it, before the gateway masks the request and before the app restores the
	/// answer: every message the model was sent, as text, and the text it wrote.
	public record ModelCall(String read, String written) {
	}

	/// Counts the model calls, the judge's included, and the tokens they spent, for the report: each is one request
	/// against the provider's quota, or two when the SDK retries it. It keeps what each call read and wrote too, so a
	/// case can follow a value through the model's input and output. It knows no cost: the report's turn cost is the
	/// chat's alone, read from the turns' spans ([ChatEvalSupport]).
	///
	/// Public for triage's evaluation, whose judge reads what triage's model read.
	public static final class ModelRequestRecorder implements ObservationHandler<ChatModelObservationContext> {

		private final AtomicInteger count = new AtomicInteger();

		private final AtomicLong inputTokens = new AtomicLong();

		private final AtomicLong cachedInputTokens = new AtomicLong();

		private final AtomicLong cacheWriteTokens = new AtomicLong();

		private final AtomicLong outputTokens = new AtomicLong();

		private final List<ModelCall> calls = new CopyOnWriteArrayList<>();

		@Override
		public boolean supportsContext(Observation.Context context) {
			return context instanceof ChatModelObservationContext;
		}

		@Override
		public void onStop(ChatModelObservationContext context) {
			count.incrementAndGet();
			var response = context.getResponse();
			calls.add(new ModelCall(textSent(context.getRequest()), response == null ? "" : textAnswered(response)));
			if (response != null) {
				var usage = response.getMetadata().getUsage();
				inputTokens.addAndGet(Objects.requireNonNullElse(usage.getPromptTokens(), 0));
				cachedInputTokens.addAndGet(Objects.requireNonNullElse(usage.getCacheReadInputTokens(), 0L));
				cacheWriteTokens.addAndGet(Objects.requireNonNullElse(usage.getCacheWriteInputTokens(), 0L));
				outputTokens.addAndGet(Objects.requireNonNullElse(usage.getCompletionTokens(), 0));
			}
		}

		/// The calls since the last reset, oldest first.
		public List<ModelCall> calls() {
			return List.copyOf(calls);
		}

		private static String textSent(Prompt prompt) {
			return String.join("\n", prompt.getInstructions()
					.stream()
					.flatMap(message -> message instanceof ToolResponseMessage tools
							? tools.getResponses().stream().map(ToolResponseMessage.ToolResponse::responseData)
							: Stream.ofNullable(message.getText()))
					.toList());
		}

		private static String textAnswered(ChatResponse response) {
			return String.join("", response.getResults()
					.stream()
					.map(generation -> generation.getOutput().getText())
					.filter(Objects::nonNull)
					.toList());
		}

		ChatEvalReport.Spend spend(Duration duration) {
			return new ChatEvalReport.Spend(count.get(), inputTokens.get(), cachedInputTokens.get(),
					cacheWriteTokens.get(), outputTokens.get(), BigDecimal.ZERO, duration);
		}

		/// What the calls since the last reset requested and spent, for a report that sums them up.
		public Totals totals() {
			return new Totals(count.get(), inputTokens.get(), cachedInputTokens.get(), cacheWriteTokens.get(),
					outputTokens.get());
		}

		/// The model requests and tokens of a set of calls. Cached input tokens are part of the input tokens.
		public record Totals(int requests, long inputTokens, long cachedInputTokens, long cacheWriteTokens,
				long outputTokens) {

			public static final Totals NONE = new Totals(0, 0, 0, 0, 0);

			public Totals plus(Totals other) {
				return new Totals(requests + other.requests, inputTokens + other.inputTokens,
						cachedInputTokens + other.cachedInputTokens, cacheWriteTokens + other.cacheWriteTokens,
						outputTokens + other.outputTokens);
			}

			@Override
			public String toString() {
				return requests + " requests, " + inputTokens + " input tokens of which " + cachedInputTokens
						+ " read from the cache, " + cacheWriteTokens + " written to it, " + outputTokens
						+ " output tokens";
			}

		}

		public void reset() {
			count.set(0);
			inputTokens.set(0);
			cachedInputTokens.set(0);
			cacheWriteTokens.set(0);
			outputTokens.set(0);
			calls.clear();
		}

	}

	/// The app's embedding model, which fails while a case asks its question through [#during], as it fails when
	/// LiteLLM's provider is down: the search of the knowledge base throws, and the model reads
	/// [ChatConfiguration#KNOWLEDGE_FAILURE]. The embedding model fails rather than Presidio, whose outage ends the
	/// question at the gateway (chat ADR 0009). It is a bean of the context the evaluations share, because a spy of
	/// one class would start a context and its containers for that class alone. A scheduled import that embeds
	/// meanwhile stops at its source and takes it up on its next run.
	static final class EmbeddingOutage implements EmbeddingModel {

		private final EmbeddingModel embeddingModel;

		private volatile boolean failing;

		EmbeddingOutage(EmbeddingModel embeddingModel) {
			this.embeddingModel = embeddingModel;
		}

		/// What `question` returns, asked while every embedding fails.
		<T> T during(Supplier<T> question) {
			failing = true;
			try {
				return question.get();
			}
			finally {
				failing = false;
			}
		}

		@Override
		public EmbeddingResponse call(EmbeddingRequest request) {
			failWhileSwitchedOff();
			return embeddingModel.call(request);
		}

		@Override
		public float[] embed(Document document) {
			failWhileSwitchedOff();
			return embeddingModel.embed(document);
		}

		@Override
		public int dimensions() {
			return embeddingModel.dimensions();
		}

		private void failWhileSwitchedOff() {
			if (failing) {
				throw new IllegalStateException("The case switched the embedding model off");
			}
		}

	}

}
