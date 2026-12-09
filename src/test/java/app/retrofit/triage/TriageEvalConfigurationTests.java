package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThatIllegalStateException;
import static org.assertj.core.api.Assertions.assertThatNoException;

import org.junit.jupiter.api.Test;

/// The judge of rationales runs on another model than triage (triage ADR 0006): a model that grades its own rationales
/// repeats its own misreadings, so the evaluation refuses to start on such a pair of aliases.
class TriageEvalConfigurationTests {

	private static final String CONFIG = """
			model_list:
			  - model_name: triage
			    litellm_params:
			      model: gemini/gemini-3.5-flash-lite
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: triage-strong
			    litellm_params:
			      model: gemini/gemini-3.8-flash
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: judge-gemini
			    litellm_params:
			      model: gemini/gemini-3.8-flash
			      api_key: os.environ/GEMINI_API_KEY
			  - model_name: judge-vertex
			    litellm_params:
			      model: vertex_ai/gemini-3.5-flash-lite
			      vertex_project: os.environ/VERTEX_PROJECT
			  - model_name: judge-anthropic
			    litellm_params:
			      model: anthropic/claude-sonnet-5-5
			      api_key: os.environ/ANTHROPIC_API_KEY
			""";

	@Test
	void aJudgeOnAnotherModelThanTriageMayJudgeItsRationales() {
		assertThatNoException().isThrownBy(
				() -> TriageEvalConfiguration.requireAJudgeApartFromTriage(CONFIG, "triage", "judge-gemini"));
	}

	@Test
	void aJudgeOnTheModelTriageRunsOnFailsTheRunNamingTheModelAndBothAliases() {
		assertThatIllegalStateException()
				.isThrownBy(() -> TriageEvalConfiguration.requireAJudgeApartFromTriage(CONFIG, "triage-strong",
						"judge-gemini"))
				.withMessageContaining("gemini/gemini-3.8-flash")
				.withMessageContaining("triage-strong")
				.withMessageContaining("judge-gemini")
				.withMessageContaining("JUDGE_MODEL");
	}

	@Test
	void aJudgeOnTriagesModelThroughAnotherProviderFailsTheRunToo() {
		assertThatIllegalStateException()
				.isThrownBy(() -> TriageEvalConfiguration.requireAJudgeApartFromTriage(CONFIG, "triage",
						"judge-vertex"))
				.withMessageContaining("vertex_ai/gemini-3.5-flash-lite")
				.withMessageContaining("gemini/gemini-3.5-flash-lite");
	}

}
