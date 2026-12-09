package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.answer;
import static io.opentelemetry.api.common.AttributeKey.stringKey;
import static org.assertj.core.api.Assertions.assertThat;
import static org.awaitility.Awaitility.await;

import java.time.Duration;
import java.util.List;
import java.util.concurrent.TimeUnit;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;

import app.retrofit.knowledge.Visibility;
import io.opentelemetry.sdk.testing.exporter.InMemorySpanExporter;
import io.opentelemetry.sdk.trace.SdkTracerProvider;
import io.opentelemetry.sdk.trace.data.SpanData;
import tools.jackson.databind.json.JsonMapper;

/// The trace of an analysis as it leaves the app (triage ADR 0001): one trace with a span for each step, which the
/// proposal names, with the prompt version and the model alias on every span and no personal data in any text.
class TriageTracingTests extends TriageServerContext {

	private static final JsonMapper JSON = JsonMapper.builder().build();

	@Autowired
	InMemorySpanExporter exported;

	@Autowired
	SdkTracerProvider tracerProvider;

	@Autowired
	TriagePrompt prompt;

	/// The app exports its traces only while support staff have switched that on, and masks them itself only while
	/// they have switched that on (chat ADR 0007 and 0018).
	@BeforeEach
	void exportTheAppsTraces() {
		jdbc.sql("UPDATE chat_setting SET app_traces_exported = true, presidio_in_app = true").update();
		tracerProvider.forceFlush().join(5, TimeUnit.SECONDS);
		exported.reset();
	}

	@AfterEach
	void restoreTheSettings() {
		jdbc.sql("UPDATE chat_setting SET app_traces_exported = false, presidio_in_app = false").update();
	}

	@Test
	void anAnalysisIsOneTraceWithASpanForEachStepThatCarriesThePromptVersionAndTheAliasAndNoPersonalData() {
		masker.masking("Greta Lind");
		var reference = raise("Greta Lind cannot sign in", "Greta Lind gets an error.");
		knowledge.query("<PERSON> cannot sign in\n\n<PERSON> gets an error.");
		knowledge.article("sso-and-sign-in", new Visibility.Public(), "SSO and sign-in", "Outages",
				"Ask Greta Lind about the status page.", 0.1f);
		model.script(answer("{}"), answer(proposal("BUG", "HIGH", "Sign-in fails.", "[\"sso-and-sign-in\"]", "[]")));

		worker.processDue();

		var traceId = triage(reference).get("proposal").get("traceId").asString();
		var spans = trace(traceId);
		assertThat(spans).extracting(SpanData::getName).filteredOn(name -> name.startsWith("triage "))
				.containsExactlyInAnyOrder("triage analysis", "triage masking", "triage retrieval", "triage masking",
						"triage validation", "triage validation", "triage write");
		var root = span(spans, "triage analysis");
		assertThat(root.getParentSpanContext().isValid()).isFalse();
		assertThat(spans).allSatisfy(span -> {
			assertThat(text(span, "retrofit.prompt.name")).isEqualTo("triage-system");
			assertThat(text(span, "retrofit.prompt.version")).isEqualTo(prompt.version());
			assertThat(text(span, "retrofit.model.alias")).isEqualTo("triage");
			assertThat(text(span, "retrofit.ticket.reference")).isEqualTo(reference);
		});
		assertThat(text(root, "openinference.span.kind")).isEqualTo("CHAIN");
		assertThat(text(span(spans, "triage write"), "openinference.span.kind")).isEqualTo("CHAIN");

		var retrieval = span(spans, "triage retrieval");
		assertThat(text(retrieval, "openinference.span.kind")).isEqualTo("RETRIEVER");
		assertThat(text(retrieval, "input.value")).isEqualTo("<PERSON> cannot sign in\n\n<PERSON> gets an error.");
		assertThat(text(retrieval, "retrieval.documents.0.document.content"))
				.isEqualTo("Ask <PERSON> about the status page.");
		assertThat(JSON.readTree(text(retrieval, "retrieval.documents.0.document.metadata")).get("source").asString())
				.isEqualTo("sso-and-sign-in");

		var modelCalls = spans.stream().filter(span -> "chat".equals(text(span, "gen_ai.operation.name"))).toList();
		assertThat(modelCalls).hasSize(2).allSatisfy(span -> {
			assertThat(text(span, "openinference.span.kind")).isEqualTo("LLM");
			assertThat(span.getParentSpanId()).isEqualTo(root.getSpanId());
			var input = JSON.readTree(text(span, "gen_ai.input.messages"));
			assertThat(input.get(0).get("role").asString()).isEqualTo("system");
			assertThat(input.get(1).get("parts").get(0).get("content").asString())
					.contains("Title: <PERSON> cannot sign in");
		});
		assertThat(modelCalls).extracting(span -> JSON.readTree(text(span, "gen_ai.output.messages")).get(0)
				.get("parts").get(0).get("content").asString()).anyMatch(output -> output.contains("Sign-in fails."));
		assertThat(spans.stream().filter(span -> span.getName().equals("triage validation"))
				.map(span -> text(span, "retrofit.triage.answer.valid"))).containsExactlyInAnyOrder("false", "true");
		assertThat(spans).flatExtracting(span -> span.getAttributes().asMap().values())
				.noneMatch(value -> value.toString().contains("Greta"));
	}

	/// The spans of the trace, once its root, which ends last, was exported.
	private List<SpanData> trace(String traceId) {
		await().atMost(Duration.ofSeconds(10)).untilAsserted(() -> {
			tracerProvider.forceFlush().join(5, TimeUnit.SECONDS);
			assertThat(exported.getFinishedSpanItems()).anySatisfy(span -> {
				assertThat(span.getTraceId()).isEqualTo(traceId);
				assertThat(span.getName()).isEqualTo("triage analysis");
			});
		});
		return exported.getFinishedSpanItems().stream().filter(span -> span.getTraceId().equals(traceId)).toList();
	}

	private static SpanData span(List<SpanData> spans, String name) {
		return spans.stream().filter(span -> span.getName().equals(name)).findFirst().orElseThrow();
	}

	private static String text(SpanData span, String key) {
		return span.getAttributes().get(stringKey(key));
	}

}
