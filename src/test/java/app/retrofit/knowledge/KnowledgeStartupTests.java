package app.retrofit.knowledge;

import static org.assertj.core.api.Assertions.assertThat;
import static org.awaitility.Awaitility.await;

import java.time.Duration;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.extension.ExtendWith;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.health.actuate.endpoint.HealthEndpoint;
import org.springframework.boot.health.contributor.Status;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.boot.test.system.CapturedOutput;
import org.springframework.boot.test.system.OutputCaptureExtension;
import org.springframework.context.annotation.Import;

import app.retrofit.TestcontainersConfiguration;

/// The app starts and stays healthy with LiteLLM and Presidio stopped (knowledge ADR 0003): the import runs in the
/// background, reaches neither and leaves its sources to its next run.
///
/// It needs the real embedding model and masker, so it runs without the `test` profile and its stubs, in a context of
/// its own; without a web server, to keep that context cheap.
@SpringBootTest(properties = { "LITELLM_URL=" + KnowledgeStartupTests.STOPPED, "LITELLM_KEY=unused",
		"PRESIDIO_ANALYZER_URL=" + KnowledgeStartupTests.STOPPED,
		"PRESIDIO_ANONYMIZER_URL=" + KnowledgeStartupTests.STOPPED, "management.tracing.export.enabled=false",
		"management.opentelemetry.tracing.export.otlp.endpoint=unused",
		"TRIAGE_ACCOUNT_ID=00000000-0000-0000-0000-000000000000", "PHOENIX_URL=unused" })
@Import(TestcontainersConfiguration.class)
@ExtendWith(OutputCaptureExtension.class)
class KnowledgeStartupTests {

	/// Only root may listen on port 1, so nothing does: every connection is refused at once.
	static final String STOPPED = "http://127.0.0.1:1";

	@Autowired
	HealthEndpoint health;

	@Test
	void theAppStartsAndStaysHealthyWithLiteLlmAndPresidioStopped(CapturedOutput output) {
		await().atMost(Duration.ofSeconds(30))
				.untilAsserted(() -> assertThat(output.getOut()).contains("The knowledge import stopped at"));

		assertThat(health.health().getStatus()).isEqualTo(Status.UP);
	}

}
