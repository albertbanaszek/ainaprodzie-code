package app.retrofit.triage;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Map;
import java.util.Queue;
import java.util.TreeMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.Executors;

import org.jspecify.annotations.Nullable;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.context.annotation.Bean;
import org.springframework.http.HttpHeaders;
import org.springframework.http.MediaType;
import org.springframework.test.context.DynamicPropertyRegistrar;

import com.sun.net.httpserver.HttpServer;

import tools.jackson.databind.json.JsonMapper;

/// A chat completions endpoint that answers without streaming, as LiteLLM answers triage: scripted answers with their
/// usage and, in the `x-litellm-response-cost` and `x-litellm-model-name` headers, their cost and provider model. It records every request it receives. For the
/// suite that runs the real model client; the others script the model.
final class StubLiteLlm {

	private static final JsonMapper JSON = JsonMapper.builder().build();

	/// One request as it arrived: its headers, under names of any case, and its JSON body.
	record Request(Map<String, List<String>> headers, String body) {
	}

	/// One scripted response: the status, the body, and the cost and provider model headers, if any.
	record Response(int status, String body, @Nullable String cost, @Nullable String providerModel) {

		/// This response naming `providerModel` as the model that answered, in `x-litellm-model-name`.
		Response answeredBy(String providerModel) {
			return new Response(status, body, cost, providerModel);
		}

	}

	private final HttpServer server;

	private final Queue<Response> responses = new ConcurrentLinkedQueue<>();

	private final List<Request> requests = new CopyOnWriteArrayList<>();

	StubLiteLlm() throws IOException {
		server = HttpServer.create(new InetSocketAddress("localhost", 0), 0);
		server.setExecutor(Executors.newVirtualThreadPerTaskExecutor());
		server.createContext("/", exchange -> {
			var headers = new TreeMap<String, List<String>>(String.CASE_INSENSITIVE_ORDER);
			headers.putAll(exchange.getRequestHeaders());
			requests.add(new Request(headers,
					new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8)));
			var response = responses.size() > 1 ? responses.poll() : responses.peek();
			var body = response.body().getBytes(StandardCharsets.UTF_8);
			exchange.getResponseHeaders().add(HttpHeaders.CONTENT_TYPE, MediaType.APPLICATION_JSON_VALUE);
			if (response.cost() != null) {
				exchange.getResponseHeaders().add(ResponseCosts.COST_HEADER, response.cost());
			}
			if (response.providerModel() != null) {
				exchange.getResponseHeaders().add(ResponseCosts.PROVIDER_MODEL_HEADER, response.providerModel());
			}
			exchange.sendResponseHeaders(response.status(), body.length);
			try (var out = exchange.getResponseBody()) {
				out.write(body);
			}
		});
		server.start();
	}

	/// The next requests get these responses in order, the last one again for every later request; the requests
	/// recorded so far are forgotten.
	void script(Response... script) {
		responses.clear();
		requests.clear();
		responses.addAll(List.of(script));
	}

	/// Every request since the script was set, oldest first.
	List<Request> requests() {
		return List.copyOf(requests);
	}

	/// The model answering `content` for these tokens, at `cost` US dollars when LiteLLM knows the model's price.
	static Response answer(String content, int promptTokens, int completionTokens, @Nullable String cost) {
		var body = JSON.createObjectNode().put("id", "chatcmpl-1").put("object", "chat.completion").put("created", 1)
				.put("model", "triage");
		var choice = body.putArray("choices").addObject().put("index", 0).put("finish_reason", "stop");
		choice.putObject("message").put("role", "assistant").put("content", content);
		body.putObject("usage").put("prompt_tokens", promptTokens).put("completion_tokens", completionTokens)
				.put("total_tokens", promptTokens + completionTokens);
		return new Response(200, body.toString(), cost, null);
	}

	/// LiteLLM answering with an error status.
	static Response error(int status) {
		return new Response(status, "{\"error\":{\"message\":\"No\",\"type\":\"error\",\"param\":null,\"code\":\""
				+ status + "\"}}", null, null);
	}

	void stop() {
		server.stop(0);
	}

	/// The stub as the model client's endpoint.
	@TestConfiguration(proxyBeanMethods = false)
	static class Wiring {

		@Bean(destroyMethod = "stop")
		StubLiteLlm stubLiteLlm() throws IOException {
			return new StubLiteLlm();
		}

		@Bean
		DynamicPropertyRegistrar liteLlmProperties(StubLiteLlm liteLlm) {
			return registry -> {
				registry.add("spring.ai.openai.base-url", () -> "http://localhost:" + liteLlm.server.getAddress().getPort());
				registry.add("spring.ai.openai.api-key", () -> "sk-stub");
			};
		}

	}

}
