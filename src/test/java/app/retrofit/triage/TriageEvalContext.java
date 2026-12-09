package app.retrofit.triage;

import org.junit.jupiter.api.Tag;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.context.annotation.Import;

import app.retrofit.TestcontainersConfiguration;

/// One context for triage's evaluations (triage ADR 0006, chat ADR 0003): the demo data, and LiteLLM and Presidio in
/// Testcontainers ([TriageEvalConfiguration]). The evaluations extend this class instead of declaring their own
/// annotations, so a run of both starts the containers once and calibrates the judge once.
@Tag("eval")
@SpringBootTest(properties = { "spring.liquibase.contexts=schema,dev",
		// A delayed analysis is due again by the next round of the worker.
		"retrofit.triage.backoff.initial=5s", "retrofit.triage.backoff.max=5s",
		"management.tracing.export.enabled=false", "management.opentelemetry.tracing.export.otlp.endpoint=unused" })
@Import({ TestcontainersConfiguration.class, TriageEvalConfiguration.class })
abstract class TriageEvalContext {
}
