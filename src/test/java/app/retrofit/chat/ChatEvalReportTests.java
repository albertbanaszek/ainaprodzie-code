package app.retrofit.chat;

import static org.assertj.core.api.Assertions.assertThat;

import java.math.BigDecimal;
import java.time.Duration;
import java.util.List;

import org.junit.jupiter.api.Test;

/// The evaluation report names the prompt it ran against first, so two runs can be compared case by case (chat ADR
/// 0003, chat ADR 0008), then each alias with the provider model that answered for it, and what each case spent, its
/// turns' cost in US dollars included (chat ADR 0023), so runs on different models compare on cost and speed.
class ChatEvalReportTests {

	private static final List<SystemPrompt> PROMPTS = List.of(
			new SystemPrompt("chat-system-customer", "You are...", "9a1053072c85"),
			new SystemPrompt("chat-system-support", "You are...", "0b7c2d4e6f81"));

	private final ChatEvalReport report = new ChatEvalReport();

	@Test
	void theReportStartsWithEachPromptVariantsNameAndVersionAndTheAliasesThenListsTheCasesInTheOrderTheyRan() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.passed("Case 2: support staff ask which new tickets breached the SLA", spend(3));
		report.passed("Case 1: a customer asks in Polish", spend(2));

		assertThat(report.render())
				.startsWith("Prompt variants chat-system-customer 9a1053072c85, chat-system-support 0b7c2d4e6f81, "
						+ "model alias chat-gemini (not called), judge alias judge-gemini (not called)\n")
				.containsSubsequence("Case 2: support staff ask", "| passed | 3 |", "Case 1: a customer asks",
						"| passed | 2 |");
	}

	@Test
	void theFirstLineNamesTheProviderModelThatAnsweredForEachAlias() {
		report.prompts(PROMPTS, "chat-anthropic", "judge-gemini");
		report.answered("chat-anthropic", "anthropic/claude-haiku-5-5");
		report.answered("judge-gemini", "gemini/gemini-3.8-flash");

		assertThat(report.render())
				.contains(", model alias chat-anthropic (anthropic/claude-haiku-5-5), judge alias judge-gemini "
						+ "(gemini/gemini-3.8-flash)\n");
	}

	@Test
	void anAliasAnsweredByMoreThanOneModelIsMixedAndNamesThemInTheOrderTheyFirstAnswered() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.answered("chat-gemini", "gemini/gemini-3.5-flash-lite");
		report.answered("chat-gemini", "anthropic/claude-haiku-5-5");
		report.answered("chat-gemini", "gemini/gemini-3.5-flash-lite");

		assertThat(report.render()).contains(
				"model alias chat-gemini (mixed: gemini/gemini-3.5-flash-lite, anthropic/claude-haiku-5-5), judge");
	}

	@Test
	void eachCaseShowsItsTokensItsCacheUsageItsTurnsCostAndTimeAndTheLastLineTheirSum() {
		report.prompts(PROMPTS, "chat-anthropic", "judge-gemini");
		report.passed("Case 1: a customer asks in Polish", new ChatEvalReport.Spend(2, 4000, 3000, 200, 150,
				new BigDecimal("0.0012345"), Duration.ofMillis(2340)));
		report.passed("Case 2: support staff ask", new ChatEvalReport.Spend(3, 6000, 0, 1000, 250,
				new BigDecimal("1.2E-5"), Duration.ofMillis(5000)));

		assertThat(report.render()).contains("| Output tokens | Turn cost (USD) | Seconds |")
				.contains("| passed | 2 | 4000 | 3000 | 200 | 150 | 0.001235 | 2.3 |")
				.contains("| passed | 3 | 6000 | 0 | 1000 | 250 | 0.000012 | 5.0 |")
				.endsWith("2 of 2 cases passed, 5 model requests, 10000 input tokens (3000 cached, 1200 written to the"
						+ " cache), 400 output tokens, 0.001247 US dollars for the chat's turns, 7.3 s.\n");
	}

	@Test
	void aFailedCaseShowsItsFailureOnOneLine() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.failed("Case 3: another organization's ticket", spend(2),
				new AssertionError("[tool results] \nExpecting the answer to say | not found\n  but was: RET-1015"));

		assertThat(report.render())
				.contains("| failed: [tool results] Expecting the answer to say \\| not found but was: RET-1015 | 2 |")
				.contains("0 of 1 cases passed, 2 model requests");
	}

	@Test
	void aLongFailureIsCutShort() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.failed("Case 9: a follow-up", spend(5), new AssertionError("x".repeat(500)));

		assertThat(report.render()).contains("| failed: " + "x".repeat(300) + "… | 5 |");
	}

	@Test
	void aCaseThatWasRunAgainIsNamedWithItsAttemptsAndTheReportSaysWhatTheRerunKept() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.passed("Case 16: a follow-up", spend(2));
		report.reran(new EvalReruns.Rerun("Case 16: a follow-up", 2, true, List.of("the answer named RET-1015")));

		assertThat(report.render())
				.contains("1 of 1 cases passed")
				.contains("- Case 16: a follow-up: passed on attempt 2 of 3. Attempt 1: the answer named RET-1015")
				.contains("not a case run alone");
	}

	@Test
	void aReportWithoutRerunsAndResendsHasNoSectionForThem() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.passed("Case 1: a customer asks in Polish", spend(2));

		assertThat(report.render()).doesNotContain("Reruns").doesNotContain("sent again");
	}

	@Test
	void aJudgeCallThatWasSentAgainIsNamedWithItsCase() {
		report.prompts(PROMPTS, "chat-gemini", "judge-gemini");
		report.passed("Case 4: declines politely", spend(2));
		report.resent("Case 4: declines politely", List.of(new JudgeCalls.Resent(1, "HTTP 503")));

		assertThat(report.render())
				.contains("- Case 4: declines politely: a judge call was sent again after attempt 1 of 3 ended "
						+ "without an answer: HTTP 503");
	}

	private static ChatEvalReport.Spend spend(int modelRequests) {
		return new ChatEvalReport.Spend(modelRequests, 0, 0, 0, 0, BigDecimal.ZERO, Duration.ZERO);
	}

}
