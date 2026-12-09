package app.retrofit.chat;

import static org.assertj.core.api.Assertions.assertThat;
import static org.junit.jupiter.api.Assumptions.assumeTrue;
import static org.junit.platform.engine.discovery.DiscoverySelectors.selectClass;

import java.lang.reflect.Field;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIf;
import org.junit.jupiter.api.extension.ExtendWith;
import org.junit.jupiter.api.extension.RegisterExtension;
import org.junit.platform.engine.TestExecutionResult;
import org.junit.platform.testkit.engine.EngineTestKit;
import org.junit.platform.testkit.engine.Events;

/// A failed case of a case-based evaluation is run again, up to twice, and the report names the rerun (chat ADR
/// 0025). The scripted classes below are run through the real Jupiter engine, so the extension is tested as the
/// evaluations use it: with their `@BeforeEach` and `@AfterEach`, and a result the engine reports.
class EvalRerunsTests {

	/// Set while a test of this class runs the scripted classes, so a run of the whole test tree does not take them
	/// for tests of their own.
	private static volatile boolean driven;

	static boolean driven() {
		return driven;
	}

	private static final List<String> STEPS = new CopyOnWriteArrayList<>();

	private static Events run(Class<?> scripted) {
		STEPS.clear();
		driven = true;
		try {
			return EngineTestKit.engine("junit-jupiter").selectors(selectClass(scripted)).execute().testEvents();
		}
		finally {
			driven = false;
		}
	}

	@Test
	void aCaseThatFailsOnceAndThenPassesPassesTheRunAndTheReportNamesItWithTwoAttempts() {
		var events = run(FailsOnce.class);

		events.assertStatistics(statistics -> statistics.succeeded(1).failed(0));
		assertThat(FailsOnce.RERUNS.reruns()).singleElement().satisfies(rerun -> {
			assertThat(rerun.name()).isEqualTo("theCase()");
			assertThat(rerun.attempts()).isEqualTo(2);
			assertThat(rerun.passed()).isTrue();
		});
		assertThat(EvalReruns.section(FailsOnce.RERUNS.reruns()))
				.contains("theCase(): passed on attempt 2 of 3", "Attempt 1: the answer differed")
				.contains("not a case run alone");
	}

	@Test
	void aRerunRepeatsTheCasesSetUpAndTearDown() {
		run(FailsOnce.class);

		assertThat(STEPS).containsExactly("set up", "case 1", "tear down", "set up", "case 2", "tear down");
	}

	@Test
	void aCaseThatFailsThreeTimesFailsTheRunWithItsLastFailureAndTheReportSaysItTookThreeAttempts() {
		var events = run(FailsEveryTime.class);

		events.assertStatistics(statistics -> statistics.succeeded(0).failed(1));
		assertThat(STEPS).filteredOn(step -> step.startsWith("case")).containsExactly("case 1", "case 2", "case 3");
		assertThat(events.failed().stream()
				.map(event -> event.getRequiredPayload(TestExecutionResult.class).getThrowable().orElseThrow()))
				.singleElement()
				.satisfies(failure -> assertThat(failure).hasMessage("the answer differed on attempt 3"));
		assertThat(FailsEveryTime.RERUNS.reruns()).singleElement().satisfies(rerun -> {
			assertThat(rerun.attempts()).isEqualTo(3);
			assertThat(rerun.passed()).isFalse();
		});
		assertThat(EvalReruns.section(FailsEveryTime.RERUNS.reruns())).contains("theCase(): failed all 3 attempts");
	}

	@Test
	void aCaseThatPassesIsNotRerunAndTheReportHasNoSection() {
		var events = run(Passes.class);

		events.assertStatistics(statistics -> statistics.succeeded(1));
		assertThat(Passes.RERUNS.reruns()).isEmpty();
		assertThat(EvalReruns.section(Passes.RERUNS.reruns())).isEmpty();
	}

	@Test
	void anAssumptionThatFailsIsNotARerun() {
		var events = run(Aborts.class);

		events.assertStatistics(statistics -> statistics.aborted(1));
		assertThat(Aborts.RERUNS.reruns()).isEmpty();
	}

	/// A threshold is not passed by trying again (chat ADR 0025): a rerun is the extension, so an evaluation that
	/// scores a whole dataset registers none, directly or through a class it extends.
	@Test
	void aThresholdBasedEvaluationRegistersNoRerun() throws ClassNotFoundException {
		for (var name : List.of("app.retrofit.triage.TriageEval", "app.retrofit.knowledge.KnowledgeRetrievalEval",
				"app.retrofit.triage.RationaleJudgeEval")) {
			for (var type = Class.forName(name); type != null; type = type.getSuperclass()) {
				for (Field field : type.getDeclaredFields()) {
					assertThat(field.getType()).as("%s.%s", name, field.getName())
							.isNotIn(EvalReruns.class, ChatEvalSupport.Reporter.class);
				}
				assertThat(type.getAnnotationsByType(ExtendWith.class)).as("%s extensions", name)
						.noneMatch(extend -> List.of(extend.value()).contains(EvalReruns.class));
			}
		}
	}

	@EnabledIf("app.retrofit.chat.EvalRerunsTests#driven")
	static class FailsOnce {

		@RegisterExtension
		static final EvalReruns RERUNS = new EvalReruns();

		@BeforeEach
		void setUp() {
			STEPS.add("set up");
		}

		@AfterEach
		void tearDown() {
			STEPS.add("tear down");
		}

		@Test
		void theCase() {
			var attempt = STEPS.stream().filter(step -> step.startsWith("case")).count() + 1;
			STEPS.add("case " + attempt);
			if (attempt == 1) {
				throw new AssertionError("the answer differed");
			}
		}

	}

	@EnabledIf("app.retrofit.chat.EvalRerunsTests#driven")
	static class FailsEveryTime {

		@RegisterExtension
		static final EvalReruns RERUNS = new EvalReruns();

		@Test
		void theCase() {
			var attempt = STEPS.stream().filter(step -> step.startsWith("case")).count() + 1;
			STEPS.add("case " + attempt);
			throw new AssertionError("the answer differed on attempt " + attempt);
		}

	}

	@EnabledIf("app.retrofit.chat.EvalRerunsTests#driven")
	static class Passes {

		@RegisterExtension
		static final EvalReruns RERUNS = new EvalReruns();

		@Test
		void theCase() {
		}

	}

	@EnabledIf("app.retrofit.chat.EvalRerunsTests#driven")
	static class Aborts {

		@RegisterExtension
		static final EvalReruns RERUNS = new EvalReruns();

		@Test
		void theCase() {
			assumeTrue(false);
		}

	}

}
