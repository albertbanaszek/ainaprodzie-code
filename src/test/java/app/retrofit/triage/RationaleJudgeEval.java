package app.retrofit.triage;

import static org.assertj.core.api.SoftAssertions.assertSoftly;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.beans.factory.annotation.Value;

import app.retrofit.chat.AnsweringModelRecorder;
import app.retrofit.chat.ChatEvalConfiguration;
import app.retrofit.chat.JudgeCalls;
import app.retrofit.triage.RationaleCalibrationDataset.Labelled;

/// The calibration of the judge of rationales against a real model (triage ADR 0006, chat ADR 0003): the judge reads
/// the rationales of [RationaleCalibrationDataset], each labelled by hand as grounded or not, and its accuracy and
/// Cohen's kappa against those labels have to reach [RationaleJudgeCalibration#THRESHOLDS]. [TriageEval] reads the
/// judge's verdicts on triage's own rationales only when they do.
///
/// The run fails, as [TriageEval] does, when the judge's alias was answered by a model that `litellm/config.yaml` does
/// not name for it, or without naming one.
///
/// Run with `./mvnw test -Peval -Dtest=RationaleJudgeEval` and the key of the judge's alias exported (`JUDGE_MODEL`;
/// `GEMINI_API_KEY` for the committed `judge-gemini`), beside the keys of the context's other aliases. The report goes
/// to `target/rationale-judge-eval-report.md`.
class RationaleJudgeEval extends TriageEvalContext {

	@Autowired
	RationaleJudgeCalibration calibration;

	@Autowired
	AnsweringModelRecorder answeringModels;

	@Autowired
	JudgeCalls judgeCalls;

	@Value(ChatEvalConfiguration.JUDGE_MODEL)
	String judgeAlias;

	@Test
	void theJudgeFindsTheRationalesAsTheyAreLabelledByHandOftenEnough() throws IOException, InterruptedException {
		var agreement = calibration.agreement();
		var thresholds = RationaleJudgeCalibration.THRESHOLDS;
		var rationales = RationaleCalibrationDataset.RATIONALES;
		var text = "Judge alias " + judgeAlias + ": " + rationales.size() + " rationales labelled by hand, "
				+ rationales.stream().filter(Labelled::grounded).count() + " of them as grounded.\n\n"
				+ agreement.render(thresholds)
				+ JudgeCalls.section(judgeCalls.resent().stream().map(sent -> "The run: " + sent.line()).toList());
		System.out.println(text);
		var file = Path.of("target", "rationale-judge-eval-report.md");
		Files.createDirectories(file.getParent());
		Files.writeString(file, text);

		assertSoftly(softly -> {
			softly.assertThat(agreement.accuracy()).as("accuracy, disagreements in the report")
					.isGreaterThanOrEqualTo(thresholds.accuracy());
			softly.assertThat(agreement.kappa()).as("Cohen's kappa, disagreements in the report")
					.isGreaterThanOrEqualTo(thresholds.kappa());
		});
	}

	/// The calibration's answers are in the context's recorder whichever class asked for them, because neither class
	/// takes them out.
	@Test
	void theJudgeThatAnsweredIsTheOneTheGatewaysConfigNames() throws IOException, InterruptedException {
		calibration.agreement();
		var config = Files.readString(ChatEvalConfiguration.LITELLM_CONFIG);
		var answered = answeringModels.answered().getOrDefault(judgeAlias, List.of());

		assertSoftly(softly -> {
			softly.assertThat(answered)
					.as("the provider models %s named in x-litellm-model-name for the calibration", judgeAlias)
					.isNotEmpty();
			softly.assertThat(ChatEvalConfiguration.foreignAnswer(config, judgeAlias, answered))
					.as("the judge's alias answered by a model that litellm/config.yaml does not name")
					.isNull();
		});
	}

}
