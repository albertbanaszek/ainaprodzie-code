package app.retrofit.phoenix;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.Executors;

import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.context.annotation.Profile;
import org.springframework.test.context.DynamicPropertyRegistrar;

import com.sun.net.httpserver.HttpServer;

/// Phoenix's REST API as far as the app calls it: it records every request and answers each with the status a test
/// sets, or stops listening as a stopped Phoenix does. The regular tests run without Phoenix, and every annotation of
/// any suite reaches this stub.
///
/// Public for triage's tests.
public final class StubPhoenix {

	/// One request as it arrived: its path with the query, and its JSON body.
	public record Request(String uri, String body) {
	}

	private final List<Request> requests = new CopyOnWriteArrayList<>();

	private final int port;

	private volatile HttpServer server;

	private volatile int status = 200;

	private volatile String body = "";

	private volatile boolean stopped;

	StubPhoenix() {
		server = listen(0);
		port = server.getAddress().getPort();
	}

	private HttpServer listen(int onPort) {
		try {
			var listening = HttpServer.create(new InetSocketAddress("localhost", onPort), 0);
			listening.setExecutor(Executors.newVirtualThreadPerTaskExecutor());
			listening.createContext("/", exchange -> {
				requests.add(new Request(exchange.getRequestURI().toString(),
						new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8)));
				var answer = body.getBytes(StandardCharsets.UTF_8);
				exchange.sendResponseHeaders(status, answer.length == 0 ? -1 : answer.length);
				exchange.getResponseBody().write(answer);
				exchange.close();
			});
			listening.start();
			return listening;
		}
		catch (IOException ex) {
			throw new UncheckedIOException(ex);
		}
	}

	public String url() {
		return "http://localhost:" + port;
	}

	/// Every request from now on is answered with `status` and no body.
	public void answering(int status) {
		answering(status, "");
	}

	/// Every request from now on is answered with `status` and `body` as plain text, as Phoenix answers an error.
	public void answering(int status, String body) {
		this.status = status;
		this.body = body;
	}

	/// Refuses every connection from now on, as a stopped Phoenix does, until [#reset].
	public void stop() {
		server.stop(0);
		stopped = true;
	}

	/// Listens again and answers 200, as a fresh stub does. The requests recorded so far stay: a decision of an
	/// earlier test may still be on its way, so a test looks for its own proposal's requests.
	public void reset() {
		answering(200);
		if (stopped) {
			server = listen(port);
			stopped = false;
		}
	}

	/// Every request received, oldest first.
	public List<Request> requests() {
		return List.copyOf(requests);
	}

	/// Gives every regular test context the stub as its Phoenix. A plain `@Configuration` found by component scanning,
	/// like the chat's `ScriptedChatModelConfiguration`, so the suites share one context.
	@Configuration(proxyBeanMethods = false)
	@Profile("test")
	static class StubPhoenixConfiguration {

		@Bean(destroyMethod = "stop")
		StubPhoenix stubPhoenix() {
			return new StubPhoenix();
		}

		@Bean
		DynamicPropertyRegistrar phoenixProperties(StubPhoenix phoenix) {
			return registry -> registry.add("retrofit.phoenix.url", phoenix::url);
		}

	}

}
