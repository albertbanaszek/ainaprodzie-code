package app.retrofit.triage;

import java.util.List;
import java.util.Locale;

/// How far the judge of rationales agrees with the labels set by hand (triage ADR 0006): the calibration's score, which
/// says whether the judge's verdicts on triage's own rationales are worth reading.
final class JudgeAgreement {

	/// One labelled rationale as the judge read it, under its name in the report, with what the judge said.
	record Judged(String name, boolean labelledGrounded, boolean judgedGrounded, String said) {

		boolean agrees() {
			return labelledGrounded == judgedGrounded;
		}

	}

	/// What the judge has to reach before its verdicts are used: each score at least its threshold.
	record Thresholds(double accuracy, double kappa) {
	}

	private final List<Judged> judged;

	JudgeAgreement(List<Judged> judged) {
		this.judged = List.copyOf(judged);
	}

	/// The share of the rationales the judge finds as they are labelled.
	double accuracy() {
		return (double) judged.stream().filter(Judged::agrees).count() / judged.size();
	}

	/// Cohen's kappa: the agreement observed beyond the agreement of two raters who share the label's and the judge's
	/// distributions and agree only by chance, over the most that could lie beyond it. 1 is full agreement, 0 is
	/// chance: a judge that finds every rationale grounded scores 0 however many rationales are grounded.
	double kappa() {
		var total = (double) judged.size();
		var observed = judged.stream().filter(Judged::agrees).count() / total;
		var labelledGrounded = judged.stream().filter(Judged::labelledGrounded).count() / total;
		var judgedGrounded = judged.stream().filter(Judged::judgedGrounded).count() / total;
		var byChance = labelledGrounded * judgedGrounded + (1 - labelledGrounded) * (1 - judgedGrounded);
		// The labels and the judge put every rationale on one side: nothing to disagree about, by chance or otherwise.
		return byChance == 1 ? 1 : (observed - byChance) / (1 - byChance);
	}

	boolean meets(Thresholds thresholds) {
		return accuracy() >= thresholds.accuracy() && kappa() >= thresholds.kappa();
	}

	/// The two scores, each with its threshold, in one line of a report.
	String summary(Thresholds thresholds) {
		return String.format(Locale.ROOT, "accuracy %.3f for at least %.3f, Cohen's kappa %.3f for at least %.3f",
				accuracy(), thresholds.accuracy(), kappa(), thresholds.kappa());
	}

	/// The agreement table, the accuracy and the kappa beside their thresholds, and every rationale the judge found
	/// other than it is labelled, with what the judge said.
	String render(Thresholds thresholds) {
		var text = new StringBuilder("| Labelled \\ judged | grounded | not grounded |\n|---|---|---|\n");
		for (var labelled : List.of(true, false)) {
			text.append("| ").append(side(labelled)).append(" | ").append(count(labelled, true)).append(" | ")
					.append(count(labelled, false)).append(" |\n");
		}
		text.append("\n| Metric | Score | Threshold | |\n|---|---|---|---|\n");
		text.append(row("Accuracy", accuracy(), thresholds.accuracy()));
		text.append(row("Cohen's kappa", kappa(), thresholds.kappa()));

		text.append("\n## Disagreements\n\n");
		var disagreements = judged.stream().filter(each -> !each.agrees()).toList();
		if (disagreements.isEmpty()) {
			text.append("None.\n");
		}
		disagreements.forEach(each -> text.append("- **").append(each.name()).append("**: labelled ")
				.append(side(each.labelledGrounded())).append(", judged ").append(side(each.judgedGrounded()))
				.append(". The judge: ").append(each.said()).append('\n'));
		return text.toString();
	}

	private long count(boolean labelledGrounded, boolean judgedGrounded) {
		return judged.stream()
				.filter(each -> each.labelledGrounded() == labelledGrounded && each.judgedGrounded() == judgedGrounded)
				.count();
	}

	private static String side(boolean grounded) {
		return grounded ? "grounded" : "not grounded";
	}

	private static String row(String metric, double score, double threshold) {
		return String.format(Locale.ROOT, "| %s | %.3f | at least %.3f | %s |%n", metric, score, threshold,
				score >= threshold ? "met" : "below");
	}

}
