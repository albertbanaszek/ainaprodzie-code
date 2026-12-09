package app.retrofit.triage;

import java.time.Duration;
import java.util.ArrayList;

import org.jspecify.annotations.Nullable;

import app.retrofit.triage.JudgeAgreement.Judged;
import app.retrofit.triage.JudgeAgreement.Thresholds;

/// The calibration of the judge of rationales (triage ADR 0006): the judge reads every rationale of
/// [RationaleCalibrationDataset], and its verdicts are measured against the labels set by hand. Its verdicts on
/// triage's own rationales are used only when that agreement meets [#THRESHOLDS].
///
/// The judge is asked once for the whole run: [RationaleJudgeEval] and [TriageEval] share their context, and so this
/// result.
final class RationaleJudgeCalibration {

	/// Set from five runs on gemini-3.8-flash, which found all 24 rationales as labelled (triage ADR 0006): one
	/// disagreement, an accuracy of 0.958 and a kappa of 0.917, still passes, and two do not.
	static final Thresholds THRESHOLDS = new Thresholds(0.95, 0.91);

	private final RationaleJudge judge;

	private final Duration delay;

	private @Nullable JudgeAgreement agreement;

	RationaleJudgeCalibration(RationaleJudge judge, Duration delay) {
		this.judge = judge;
		this.delay = delay;
	}

	synchronized JudgeAgreement agreement() throws InterruptedException {
		if (agreement == null) {
			var judged = new ArrayList<Judged>();
			for (var labelled : RationaleCalibrationDataset.RATIONALES) {
				if (!judged.isEmpty()) {
					Thread.sleep(delay);
				}
				var verdict = judge.judge(labelled.given(), labelled.rationale());
				judged.add(new Judged(labelled.name(), labelled.grounded(), verdict.grounded(), verdict.said()));
			}
			agreement = new JudgeAgreement(judged);
		}
		return agreement;
	}

}
