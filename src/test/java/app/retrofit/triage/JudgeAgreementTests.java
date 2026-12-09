package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

import app.retrofit.triage.JudgeAgreement.Judged;
import app.retrofit.triage.JudgeAgreement.Thresholds;

/// The agreement of the judge of rationales with the labels set by hand (triage ADR 0006), each score against an
/// expectation computed by hand.
class JudgeAgreementTests {

	@Test
	void theKappaIsTheAgreementBeyondWhatTheTwoDistributionsGiveByChance() {
		// Ten rationales labelled grounded, of which the judge finds nine grounded, and ten labelled not grounded, of
		// which it finds eight not grounded: 17 of 20 agree. The judge finds 11 of 20 grounded, so chance alone agrees
		// on 0.5 * 0.55 + 0.5 * 0.45 = 0.5, and the kappa is (0.85 - 0.5) / (1 - 0.5).
		var agreement = agreement(9, 1, 2, 8);

		assertThat(agreement.kappa()).isCloseTo(0.7, within(1e-9));
	}

	@Test
	void aJudgeThatFindsEveryRationaleGroundedIsOftenRightAndAgreesOnlyByChance() {
		// Eighteen of twenty rationales are labelled grounded and the judge finds all twenty grounded: it is right 18
		// times, and chance alone, 0.9 * 1 + 0.1 * 0, agrees as often.
		var agreement = agreement(18, 0, 2, 0);

		assertThat(agreement.accuracy()).isCloseTo(0.9, within(1e-9));
		assertThat(agreement.kappa()).isCloseTo(0.0, within(1e-9));
	}

	@Test
	void theKappaIsOneWhenTheLabelsAndTheJudgeFindEveryRationaleGrounded() {
		// Chance alone agrees on everything, so nothing lies beyond it; the judge was still right every time.
		assertThat(agreement(5, 0, 0, 0).kappa()).isCloseTo(1.0, within(1e-9));
	}

	@Test
	void theJudgePassesItsCalibrationOnlyWhenTheAccuracyAndTheKappaBothReachTheirThresholds() {
		// An accuracy of 0.85 and a kappa of 0.7.
		var agreement = agreement(9, 1, 2, 8);

		assertThat(agreement.meets(new Thresholds(0.85, 0.7))).isTrue();
		assertThat(agreement.meets(new Thresholds(0.9, 0.7))).isFalse();
		assertThat(agreement.meets(new Thresholds(0.85, 0.75))).isFalse();
	}

	@Test
	void theSummaryNamesEachScoreWithItsThresholdInOneLine() {
		assertThat(agreement(9, 1, 2, 8).summary(new Thresholds(0.9, 0.6)))
				.isEqualTo("accuracy 0.850 for at least 0.900, Cohen's kappa 0.700 for at least 0.600");
	}

	@Test
	void theReportPrintsTheAgreementTableAndEachScoreBesideItsThreshold() {
		assertThat(agreement(9, 1, 2, 8).render(new Thresholds(0.9, 0.6))).containsSubsequence(
				"| Labelled \\ judged | grounded | not grounded |",
				"| grounded | 9 | 1 |",
				"| not grounded | 2 | 8 |",
				"| Accuracy | 0.850 | at least 0.900 | below |",
				"| Cohen's kappa | 0.700 | at least 0.600 | met |");
	}

	@Test
	void theReportListsEveryRationaleTheJudgeFoundOtherThanLabelledWithWhatTheJudgeSaid() {
		var agreement = new JudgeAgreement(List.of(
				new Judged("Okta, a rule of Globex's addendum", false, true, "The addendum sets this rule."),
				new Judged("Double charge, as the rules say", true, false, "The rules name no double charge."),
				new Judged("Dark mode, a feature request", true, true, "The ticket asks for a dark theme.")));

		var report = agreement.render(new Thresholds(0.9, 0.6));

		assertThat(report.substring(report.indexOf("## Disagreements"))).contains(
				"- **Okta, a rule of Globex's addendum**: labelled not grounded, judged grounded. The judge: The "
						+ "addendum sets this rule.",
				"- **Double charge, as the rules say**: labelled grounded, judged not grounded. The judge: The rules "
						+ "name no double charge.")
				.doesNotContain("Dark mode");
	}

	@Test
	void theReportSaysSoWhenTheJudgeFoundEveryRationaleAsLabelled() {
		var report = agreement(3, 0, 0, 3).render(new Thresholds(0.9, 0.6));

		assertThat(report.substring(report.indexOf("## Disagreements"))).contains("None.");
	}

	/// A run with `groundedBoth` rationales labelled and judged grounded, `groundedMissed` labelled grounded and judged
	/// not grounded, `ungroundedPassed` labelled not grounded and judged grounded, and `ungroundedBoth` neither.
	private static JudgeAgreement agreement(int groundedBoth, int groundedMissed, int ungroundedPassed,
			int ungroundedBoth) {
		var judged = new ArrayList<Judged>();
		add(judged, groundedBoth, true, true);
		add(judged, groundedMissed, true, false);
		add(judged, ungroundedPassed, false, true);
		add(judged, ungroundedBoth, false, false);
		return new JudgeAgreement(judged);
	}

	private static void add(List<Judged> judged, int count, boolean labelledGrounded, boolean judgedGrounded) {
		for (var each = 0; each < count; each++) {
			judged.add(new Judged("A rationale", labelledGrounded, judgedGrounded, "Because."));
		}
	}

}
