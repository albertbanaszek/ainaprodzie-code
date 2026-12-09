package app.retrofit.knowledge;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Duration;
import java.util.List;
import java.util.Map;
import java.util.stream.Stream;

import org.jspecify.annotations.Nullable;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.test.context.DynamicPropertyRegistrar;
import org.testcontainers.containers.GenericContainer;
import org.testcontainers.containers.Network;
import org.testcontainers.containers.wait.strategy.Wait;
import org.testcontainers.utility.DockerImageName;
import org.testcontainers.utility.MountableFile;
import org.yaml.snakeyaml.Yaml;

import app.retrofit.personaldata.PresidioContainers;

/// The context of the knowledge base's evaluations (knowledge ADR 0007, chat ADR 0003): LiteLLM and Presidio in
/// Testcontainers with the images and the `config.yaml` of `compose.yaml`, so an evaluation embeds through the same
/// alias, proxy and provider as the running app, and masks with the same Presidio. A copy of the chat's evaluation
/// context, because nothing in the knowledge base may depend on the chat (knowledge ADR 0001).
///
/// It sets the environment variables `application.yml` reads, not the chat's or the knowledge base's keys, so the
/// chat's beans in the same context find their LiteLLM and Presidio too.
@TestConfiguration(proxyBeanMethods = false)
class KnowledgeEvalConfiguration {

	/// Keep in sync with the image in compose.yaml.
	static final String LITELLM_IMAGE = "ghcr.io/berriai/litellm:v1.108.8";

	private static final Path LITELLM_CONFIG = Path.of("litellm", "config.yaml");

	private static final String ENVIRONMENT_REFERENCE = "os.environ/";

	private static final String MASTER_KEY = "sk-retrofit-eval";

	private static final int PORT = 4000;

	/// LiteLLM's guardrail reaches Presidio by the names of `compose.yaml` on this network (chat ADR 0009).
	private final Network network = Network.newNetwork();

	/// LiteLLM gets the key of the embedding alias. A missing key fails the run: skipping would report an evaluation
	/// nobody ran as green.
	@Bean
	GenericContainer<?> litellmContainer(@Value("${spring.ai.openai.embedding.model}") String alias,
			GenericContainer<?> presidioAnalyzerContainer, GenericContainer<?> presidioAnonymizerContainer)
			throws IOException {
		var container = PresidioContainers.guarding(new GenericContainer<>(DockerImageName.parse(LITELLM_IMAGE))
				.withCopyFileToContainer(MountableFile.forHostPath(LITELLM_CONFIG), "/app/config.yaml")
				// The tracing callback config.yaml loads from beside itself (chat ADR 0014); with no Phoenix here, its spans
				// are dropped.
				.withCopyFileToContainer(MountableFile.forHostPath(Path.of("litellm", "phoenix_callback.py")),
						"/app/phoenix_callback.py")
				.withCommand("--config", "/app/config.yaml", "--port", String.valueOf(PORT))
				.withEnv("LITELLM_MASTER_KEY", MASTER_KEY)
				// A local model runs on the host, as in compose.yaml.
				.withExtraHost("host.docker.internal", "host-gateway")
				.withExposedPorts(PORT)
				.waitingFor(Wait.forHttp("/health/readiness").forStatusCode(200))
				.withStartupTimeout(Duration.ofMinutes(3)), network)
				.dependsOn(presidioAnalyzerContainer, presidioAnonymizerContainer);
		for (var variable : providerKeyVariables(Files.readString(LITELLM_CONFIG), alias)) {
			var key = System.getenv(variable);
			if (key == null || key.isBlank()) {
				throw new IllegalStateException(variable + " is not set. The evaluation embeds through the alias "
						+ alias + " in LiteLLM and needs its provider key: export " + variable + " and run it again.");
			}
			container.withEnv(variable, key);
		}
		return container;
	}

	/// The environment variables the alias's entries in LiteLLM's `config.yaml` read (`os.environ/...`), or none for a
	/// model that needs no key, such as a local one.
	static List<String> providerKeyVariables(String config, String alias) {
		@Nullable Object root = new Yaml().load(config);
		var models = root instanceof Map<?, ?> map && map.get("model_list") instanceof List<?> list ? list : List.of();
		var entries = models.stream()
				.filter(model -> model instanceof Map<?, ?> entry && alias.equals(entry.get("model_name")))
				.map(model -> (Map<?, ?>) model)
				.toList();
		if (entries.isEmpty()) {
			throw new IllegalStateException("litellm/config.yaml has no model " + alias + ". Uncomment its entry.");
		}
		return entries.stream()
				.flatMap(entry -> entry.get("litellm_params") instanceof Map<?, ?> parameters
						? parameters.values().stream()
						: Stream.empty())
				.flatMap(value -> value instanceof String text && text.startsWith(ENVIRONMENT_REFERENCE)
						? Stream.of(text.substring(ENVIRONMENT_REFERENCE.length()))
						: Stream.empty())
				.distinct()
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
			registry.add("LITELLM_URL", () -> url(litellmContainer, PORT));
			registry.add("LITELLM_KEY", () -> MASTER_KEY);
			registry.add("PRESIDIO_ANALYZER_URL", () -> PresidioContainers.url(presidioAnalyzerContainer));
			registry.add("PRESIDIO_ANONYMIZER_URL", () -> PresidioContainers.url(presidioAnonymizerContainer));
			// Nothing here raises a ticket, so triage has nothing to do; its account has no default without a profile.
			registry.add("TRIAGE_ACCOUNT_ID", () -> "00000000-0000-0000-0000-00000000a0a1");
			registry.add("retrofit.triage.worker.enabled", () -> "false");
			// No case reviews a proposal, so nothing is sent to Phoenix; its URL has no default without a profile.
			registry.add("PHOENIX_URL", () -> "unused");
		};
	}

	private static String url(GenericContainer<?> container, int port) {
		return "http://" + container.getHost() + ":" + container.getMappedPort(port);
	}

}
