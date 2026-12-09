package app.retrofit.triage;

import java.util.List;
import java.util.Objects;

import org.jspecify.annotations.Nullable;
import org.springframework.ai.chat.messages.Message;
import org.springframework.ai.chat.observation.ChatModelObservationContext;

import app.retrofit.knowledge.KnowledgeChunk;
import io.micrometer.common.KeyValue;
import io.micrometer.observation.Observation;
import io.micrometer.observation.ObservationFilter;
import tools.jackson.databind.json.JsonMapper;

/// The trace of one analysis (triage ADR 0001): a root span with a span each for the masking, the retrieval, every
/// model call, the validation and the write.
///
/// Every span of the trace carries the prompt's name and version and the model alias, so Phoenix can filter the
/// proposals of one prompt version (the version under the chat's key, chat ADR 0008), and its OpenInference kind. The
/// texts go under the attribute names the chat's traces use, GenAI's for the model call and OpenInference's for the
/// retrieval, because those are the names the exporter masks before a batch leaves the app (chat ADR 0007). Triage
/// masked the ticket before any of them was written; the exporter is the second layer.
final class TriageTracing implements ObservationFilter {

	static final String ANALYSIS = "retrofit.triage.analysis";

	static final String MASKING = "retrofit.triage.masking";

	static final String RETRIEVAL = "retrofit.triage.retrieval";

	static final String VALIDATION = "retrofit.triage.validation";

	static final String WRITE = "retrofit.triage.write";

	private static final String SPAN_KIND = "openinference.span.kind";

	private static final JsonMapper JSON = JsonMapper.builder().build();

	/// One analysis of the ticket `reference`, the root of its trace.
	static final class Analysis extends Observation.Context {

		private final String reference;

		private final String promptVersion;

		private final String modelAlias;

		Analysis(String reference, String promptVersion, String modelAlias) {
			this.reference = reference;
			this.promptVersion = promptVersion;
			this.modelAlias = modelAlias;
		}

	}

	/// The analysis's one search of the knowledge base: the query and, once it answered, the chunks it found.
	static final class Retrieval extends Observation.Context {

		private final String query;

		private volatile List<KnowledgeChunk> found = List.of();

		Retrieval(String query) {
			this.query = query;
		}

		void found(List<KnowledgeChunk> found) {
			this.found = List.copyOf(found);
		}

	}

	@Override
	public Observation.Context map(Observation.Context context) {
		var analysis = analysis(context);
		if (analysis == null) {
			return context;
		}
		switch (context) {
			case Retrieval retrieval -> retriever(retrieval);
			case ChatModelObservationContext model -> {
				add(model, SPAN_KIND, "LLM");
				add(model, "gen_ai.input.messages", messages(model.getRequest().getInstructions()));
				if (model.getResponse() != null) {
					add(model, "gen_ai.output.messages", messages(model.getResponse()
							.getResults()
							.stream()
							.<Message>map(generation -> generation.getOutput())
							.toList()));
				}
			}
			default -> {
				if (context.getName() != null && context.getName().startsWith("retrofit.triage.")) {
					add(context, SPAN_KIND, "CHAIN");
				}
			}
		}
		add(context, "retrofit.prompt.name", TriagePrompt.NAME);
		add(context, "retrofit.prompt.version", analysis.promptVersion);
		add(context, "retrofit.model.alias", analysis.modelAlias);
		add(context, "retrofit.ticket.reference", analysis.reference);
		return context;
	}

	/// The analysis this observation is part of, itself or an ancestor; `null` for every other observation.
	private static @Nullable Analysis analysis(Observation.ContextView context) {
		for (Observation.ContextView current = context; current != null; current = parent(current)) {
			if (current instanceof Analysis analysis) {
				return analysis;
			}
		}
		return null;
	}

	private static Observation.@Nullable ContextView parent(Observation.ContextView context) {
		var parent = context.getParentObservation();
		return parent == null ? null : parent.getContextView();
	}

	/// OpenInference's RETRIEVER: the query, and each chunk with its id, its cosine distance as the score (lower is
	/// nearer), its text and where it comes from.
	private static void retriever(Retrieval retrieval) {
		add(retrieval, SPAN_KIND, "RETRIEVER");
		add(retrieval, "input.value", retrieval.query);
		var found = retrieval.found;
		for (var index = 0; index < found.size(); index++) {
			var chunk = found.get(index);
			var document = "retrieval.documents." + index + ".document.";
			add(retrieval, document + "id", chunk.id().toString());
			add(retrieval, document + "score", Double.toString(chunk.distance()));
			add(retrieval, document + "content", chunk.markdown());
			add(retrieval, document + "metadata", JSON.createObjectNode()
					.put("source", chunk.sourceId())
					.put("title", chunk.title())
					.put("section", chunk.headingPath())
					.put("match", chunk.match().name())
					.toString());
		}
	}

	/// Messages as the GenAI semantic convention writes them: a role and its text part.
	private static String messages(List<Message> messages) {
		var array = JSON.createArrayNode();
		for (var message : messages) {
			array.addObject()
					.put("role", message.getMessageType().getValue())
					.putArray("parts")
					.addObject()
					.put("type", "text")
					.put("content", Objects.requireNonNullElse(message.getText(), ""));
		}
		return array.toString();
	}

	private static void add(Observation.Context context, String key, String value) {
		context.addHighCardinalityKeyValue(KeyValue.of(key, value));
	}

}
