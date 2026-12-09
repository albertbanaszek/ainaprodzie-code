package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

import app.retrofit.triage.JudgeAgreement.Judged;
import app.retrofit.triage.RationaleCalibrationDataset.Labelled;

/// What the calibration's thresholds let through over its dataset (triage ADR 0006): a judge that finds one rationale
/// other than labelled passes, and one that finds two does not.
class RationaleJudgeCalibrationTests {

	@Test
	void aJudgeThatFindsEveryRationaleAsLabelledPasses() {
		assertThat(agreementWith(List.of()).meets(RationaleJudgeCalibration.THRESHOLDS)).isTrue();
	}

	@Test
	void aJudgeThatFindsOneRationaleOtherThanLabelledPassesWhicheverItIs() {
		assertThat(RationaleCalibrationDataset.RATIONALES).allSatisfy(missed -> assertThat(
				agreementWith(List.of(missed)).meets(RationaleJudgeCalibration.THRESHOLDS))
				.as("with only %s found other than labelled", missed.name())
				.isTrue());
	}

	@Test
	void aJudgeThatFindsTwoRationalesOtherThanLabelledFailsWhicheverTheyAre() {
		var rationales = RationaleCalibrationDataset.RATIONALES;
		for (var first = 0; first < rationales.size(); first++) {
			for (var second = first + 1; second < rationales.size(); second++) {
				var missed = List.of(rationales.get(first), rationales.get(second));
				assertThat(agreementWith(missed).meets(RationaleJudgeCalibration.THRESHOLDS))
						.as("with %s and %s found other than labelled", missed.getFirst().name(),
								missed.getLast().name())
						.isFalse();
			}
		}
	}

	/// The agreement of a judge that finds every rationale of the dataset as it is labelled, except `missed`.
	private static JudgeAgreement agreementWith(List<Labelled> missed) {
		var judged = new ArrayList<Judged>();
		for (var labelled : RationaleCalibrationDataset.RATIONALES) {
			judged.add(new Judged(labelled.name(), labelled.grounded(),
					labelled.grounded() != missed.contains(labelled), "Because."));
		}
		return new JudgeAgreement(judged);
	}

}
