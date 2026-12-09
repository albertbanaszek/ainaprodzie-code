package app.retrofit.triage;

import java.net.URI;
import java.time.Duration;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import org.springframework.ai.openai.http.okhttp.OpenAiHttpClientBuilderCustomizer;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.autoconfigure.condition.ConditionalOnBooleanProperty;
import org.springframework.boot.context.properties.ConfigurationProperties;
import org.springframework.boot.context.properties.EnableConfigurationProperties;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.core.io.Resource;
import org.springframework.scheduling.annotation.EnableAsync;
import org.springframework.scheduling.annotation.EnableScheduling;
import org.springframework.scheduling.annotation.Scheduled;

import tools.jackson.databind.json.JsonMapper;

/// Triage's beans and its `retrofit.triage` keys, with `retrofit.phoenix.url`, where it records review decisions
/// (triage ADR 0007).
@Configuration(proxyBeanMethods = false)
@EnableConfigurationProperties(TriageConfiguration.TriageProperties.class)
@EnableAsync
class TriageConfiguration {

	/// The collection of the knowledge base whose articles for the ticket's organization every analysis gives the
	/// model in full, as it gives the two rules: an SLA addendum is policy, and a search can miss it (triage ADR 0001).
	static final String SLA_ADDENDA = "SLA addenda";

	/// `accountId`: the support staff account triage reads and writes tickets as (triage ADR 0002). `model`: the
	/// LiteLLM alias it calls (triage ADR 0001). `lease`: how long a worker holds a state it claimed, which has to
	/// outlast the longest analysis, the model's timeout, its retry and the repair call included. `maxAttempts`: how
	/// many analyses may end without a proposal before the state is failed. `backoff`: the delay after a transient
	/// failure, doubled for each one in a row up to `max` (triage ADR 0003).
	@ConfigurationProperties("retrofit.triage")
	record TriageProperties(UUID accountId, String model, Duration lease, int maxAttempts, Backoff backoff) {

		record Backoff(Duration initial, Duration max) {
		}

	}

	@Bean
	TriagePrompt triagePrompt(@Value("classpath:prompts/triage-system.st") Resource instructions,
			@Value("classpath:knowledge/prioritization-rules.md") Resource prioritizationRules,
			@Value("classpath:knowledge/escalation-rules.md") Resource escalationRules) {
		return TriagePrompt.read(instructions, List.of(prioritizationRules, escalationRules));
	}

	@Bean
	ResponseCosts responseCosts() {
		return new ResponseCosts();
	}

	@Bean
	OpenAiHttpClientBuilderCustomizer triageResponseCosts(ResponseCosts costs) {
		return builder -> builder.interceptor(costs.interceptor());
	}

	@Bean
	TriageTracing triageTracing() {
		return new TriageTracing();
	}

	@Bean
	Phoenix phoenix(@Value("${retrofit.phoenix.url}") URI url, JsonMapper json) {
		return new Phoenix(url, json);
	}

	/// The executor [ReviewAnnotator] sends on, a virtual thread for each decision: a send only waits, for Presidio
	/// and for Phoenix. It is no default candidate, so Spring Boot still configures its own `applicationTaskExecutor`,
	/// which streams the chat's answers.
	@Bean(name = ReviewAnnotator.EXECUTOR, defaultCandidate = false)
	ExecutorService reviewAnnotationsExecutor() {
		return Executors.newVirtualThreadPerTaskExecutor();
	}

	/// Runs the worker `retrofit.triage.worker.interval` after each run ends. The regular tests switch it off and call
	/// the worker themselves, with their own clock.
	@Configuration(proxyBeanMethods = false)
	@EnableScheduling
	@ConditionalOnBooleanProperty(name = "retrofit.triage.worker.enabled", matchIfMissing = true)
	static class ScheduledWorker {

		private final TriageWorker worker;

		ScheduledWorker(TriageWorker worker) {
			this.worker = worker;
		}

		@Scheduled(fixedDelayString = "${retrofit.triage.worker.interval}")
		void run() {
			worker.processDue();
		}

	}

}
