package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.springframework.ai.chat.client.ChatClient;
import org.springframework.ai.chat.messages.AssistantMessage;
import org.springframework.ai.chat.model.ChatModel;
import org.springframework.ai.chat.model.ChatResponse;
import org.springframework.ai.chat.model.Generation;
import org.springframework.ai.chat.prompt.Prompt;

import app.retrofit.chat.JudgeCalls;

/// The judge of rationales reads the model's verdict strictly: only a reply that ends in `yes` finds the rationale
/// grounded (triage ADR 0006).
class RationaleJudgeTests {

	private static final String GIVEN = """
			<ticket>
			Organization: Acme Corp
			Title: Typo on the weekly time report
			</ticket>""";

	private static final String RATIONALE = "A cosmetic problem, low by the prioritization rules.";

	private final List<Prompt> prompts = new ArrayList<>();

	@Test
	void aReplyThatEndsInYesFindsTheRationaleGroundedAndKeepsWhatTheJudgeSaid() {
		var verdict = judgeThatSays("The ticket reports a typo, and the rules name it as low.\nyes").judge(GIVEN,
				RATIONALE);

		assertThat(verdict.grounded()).isTrue();
		assertThat(verdict.said()).isEqualTo("The ticket reports a typo, and the rules name it as low. yes");
	}

	@Test
	void aReplyThatEndsInNoFindsTheRationaleNotGrounded() {
		var verdict = judgeThatSays("The rationale names an article that was not given.\nno").judge(GIVEN, RATIONALE);

		assertThat(verdict.grounded()).isFalse();
		assertThat(verdict.said()).contains("names an article that was not given");
	}

	@Test
	void aVerdictInMarkdownWithPunctuationIsStillRead() {
		assertThat(judgeThatSays("Every statement is in the ticket.\n\n**Yes.**").judge(GIVEN, RATIONALE).grounded())
				.isTrue();
	}

	@Test
	void aReplyWithoutAVerdictFindsTheRationaleNotGrounded() {
		var verdict = judgeThatSays("Yes, the ticket reports a typo, so the rationale seems mostly fine.").judge(GIVEN,
				RATIONALE);

		assertThat(verdict.grounded()).isFalse();
		assertThat(verdict.said()).contains("seems mostly fine");
	}

	@Test
	void theJudgeReadsWhatTriageWasGivenAndTheRationale() {
		judgeThatSays("yes").judge(GIVEN, RATIONALE);

		assertThat(prompts).singleElement()
				.satisfies(prompt -> assertThat(prompt.getContents()).contains(GIVEN, RATIONALE));
	}

	@Test
	void aCallThatFailsInTransportIsSentAgainAndTheReplyIsTheSecondCallsAnswer() {
		var calls = new JudgeCalls(Duration.ZERO);
		ChatModel model = prompt -> {
			prompts.add(prompt);
			if (prompts.size() == 1) {
				throw new IllegalStateException("HTTP 503");
			}
			return new ChatResponse(List.of(new Generation(new AssistantMessage("It is in the ticket.\nyes"))));
		};

		var verdict = new RationaleJudge(ChatClient.builder(model), calls).judge(GIVEN, RATIONALE);

		assertThat(verdict.grounded()).isTrue();
		assertThat(prompts).hasSize(2);
		assertThat(calls.resent()).singleElement().satisfies(resent -> assertThat(resent.failure()).contains("503"));
	}

	@Test
	void aVerdictOfNoIsNotSentAgain() {
		var calls = new JudgeCalls(Duration.ZERO);
		ChatModel model = prompt -> {
			prompts.add(prompt);
			return new ChatResponse(List.of(new Generation(new AssistantMessage("No source says it.\nno"))));
		};

		assertThat(new RationaleJudge(ChatClient.builder(model), calls).judge(GIVEN, RATIONALE).grounded()).isFalse();

		assertThat(prompts).hasSize(1);
		assertThat(calls.resent()).isEmpty();
	}

	private RationaleJudge judgeThatSays(String reply) {
		ChatModel model = prompt -> {
			prompts.add(prompt);
			return new ChatResponse(List.of(new Generation(new AssistantMessage(reply))));
		};
		return new RationaleJudge(ChatClient.builder(model), new JudgeCalls(Duration.ZERO));
	}

}
