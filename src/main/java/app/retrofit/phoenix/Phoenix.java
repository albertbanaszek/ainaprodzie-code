package app.retrofit.phoenix;

import java.io.IOException;
import java.io.InterruptedIOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.time.Duration;

import org.jspecify.annotations.Nullable;

import tools.jackson.databind.json.JsonMapper;
import tools.jackson.databind.node.ObjectNode;

/// Phoenix's REST API, for what the app records besides spans: an annotation on a trace, which a feature sends once a
/// person has judged what the trace produced (triage ADR 0007).
///
/// It calls Phoenix with a plain `HttpClient`, not with a client Spring observes: an observed call would be a trace
/// of its own in the project it annotates.
public final class Phoenix {

	/// The name of the executor bean an annotation's listener sends on: `@Async(Phoenix.EXECUTOR)`.
	public static final String EXECUTOR = "phoenixAnnotations";

	private static final Duration CONNECT_TIMEOUT = Duration.ofSeconds(2);

	private static final Duration READ_TIMEOUT = Duration.ofSeconds(5);

	// HTTP/1.1: over plain http the client's default HTTP/2 asks every connection for an h2c upgrade, which Phoenix
	// does not speak and a proxy in front of it may refuse.
	private final HttpClient http = HttpClient.newBuilder()
			.version(HttpClient.Version.HTTP_1_1)
			.connectTimeout(CONNECT_TIMEOUT)
			.build();

	private final JsonMapper json;

	private final URI traceAnnotations;

	/// `sync=true` makes Phoenix answer 404 for a trace it does not know. Asked without it, Phoenix answers 200,
	/// waits for the trace and drops the annotation silently when none comes.
	Phoenix(URI url, JsonMapper json) {
		this.json = json;
		var base = url.toString();
		this.traceAnnotations = URI.create((base.endsWith("/") ? base : base + "/") + "v1/trace_annotations?sync=true");
	}

	/// A person's judgement of what a trace produced. Phoenix keeps one annotation per `name`, trace and
	/// `identifier`, so the same annotation sent again replaces the earlier one. The mean of `score` is what
	/// Phoenix shows for `name` over a project's traces.
	public record TraceAnnotation(String traceId, String name, String identifier, String label, int score,
			@Nullable String explanation, ObjectNode metadata) {
	}

	/// What Phoenix answered an annotation with.
	public sealed interface Answer {

		record Recorded() implements Answer {
		}

		/// Phoenix holds no trace of the annotation's id.
		record UnknownTrace() implements Answer {
		}

		/// Any other answer, a 404 that does not name the trace included: that one comes from a URL that does not
		/// lead to Phoenix's API, such as a proxy's path without its prefix.
		record Refused(int status) implements Answer {
		}
	}

	/// Sends the annotation and says how Phoenix answered.
	public Answer annotate(TraceAnnotation annotation) throws IOException {
		var item = json.createObjectNode()
				.put("trace_id", annotation.traceId())
				.put("name", annotation.name())
				.put("annotator_kind", "HUMAN")
				.put("identifier", annotation.identifier());
		var result = item.putObject("result").put("label", annotation.label()).put("score", annotation.score());
		if (annotation.explanation() != null) {
			result.put("explanation", annotation.explanation());
		}
		item.set("metadata", annotation.metadata());
		var body = json.createObjectNode();
		body.putArray("data").add(item);
		var request = HttpRequest.newBuilder(traceAnnotations)
				.timeout(READ_TIMEOUT)
				.header("Content-Type", "application/json")
				.POST(HttpRequest.BodyPublishers.ofString(body.toString()))
				.build();
		HttpResponse<String> response;
		try {
			response = http.send(request, HttpResponse.BodyHandlers.ofString());
		}
		catch (InterruptedException ex) {
			Thread.currentThread().interrupt();
			throw new InterruptedIOException("Interrupted while waiting for Phoenix");
		}
		var status = response.statusCode();
		if (status >= 200 && status < 300) {
			return new Answer.Recorded();
		}
		// Phoenix answers an unknown trace in plain text that names it: "Traces with IDs <id> do not exist."
		if (status == 404 && response.body().contains(annotation.traceId())) {
			return new Answer.UnknownTrace();
		}
		return new Answer.Refused(status);
	}
}
