package app.retrofit.phoenix;

import java.net.URI;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.scheduling.annotation.EnableAsync;

import tools.jackson.databind.json.JsonMapper;

/// The one [Phoenix] client with its `retrofit.phoenix.url` key, and what an annotation's listener needs to send off
/// the thread of the request that caused it: `@EnableAsync` for the whole app, and an executor of its own.
@Configuration(proxyBeanMethods = false)
@EnableAsync
class PhoenixConfiguration {

	@Bean
	Phoenix phoenix(@Value("${retrofit.phoenix.url}") URI url, JsonMapper json) {
		return new Phoenix(url, json);
	}

	/// The executor annotations are sent on, a virtual thread for each one: a send only waits, for Presidio and for
	/// Phoenix. It is no default candidate, so Spring Boot still configures its own `applicationTaskExecutor`, which
	/// streams the chat's answers.
	@Bean(name = Phoenix.EXECUTOR, defaultCandidate = false)
	ExecutorService phoenixAnnotationsExecutor() {
		return Executors.newVirtualThreadPerTaskExecutor();
	}
}
