package app.retrofit.triage;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Objects;
import java.util.Set;
import java.util.function.Function;
import java.util.function.Predicate;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;

/// The triage evaluation's scores over its dataset (triage ADR 0006), one metric per kind of decision. The priority is
/// an ordinal scale, low to critical, so it is scored by how far a proposal lies from the expected priority.
final class TriageScore {

	/// The three values triage proposes for a ticket, the team by its name.
	record Classification(TicketCategory category, TicketPriority priority, String team) {
	}

	/// One case of the dataset as it ran, under its name in the report: what was expected, whether the ticket needs a
	/// person and the review reasons the case names, and what triage proposed, with the review reasons its proposal
	/// waits for (none for a clear-cut proposal), its rationale and what its analysis cost in US dollars, `null` when
	/// LiteLLM reported no cost.
	record Outcome(String label, Classification expected, boolean needsAPerson, Set<ReviewReason> expectedReasons,
			Classification proposed, Set<ReviewReason> reviewReasons, String rationale, @Nullable BigDecimal costUsd) {

		boolean waitsForReview() {
			return !reviewReasons.isEmpty();
		}

		private int priorityDistance() {
			return Math.abs(expected.priority().ordinal() - proposed.priority().ordinal());
		}

	}

	/// What a run has to reach: every score at least its threshold, the mean absolute error at most its own.
	record Thresholds(double categoryAccuracy, double teamAccuracy, double priorityKappa,
			double priorityMeanAbsoluteError, double reviewRecall, double reviewPrecision) {
	}

	private static final int PRIORITIES = TicketPriority.values().length;

	/// The digits after the point of a cost in dollars: one analysis on a small model costs a few hundredths of a
	/// cent.
	private static final int COST_SCALE = 6;

	private final List<Outcome> outcomes;

	TriageScore(List<Outcome> outcomes) {
		this.outcomes = List.copyOf(outcomes);
	}

	double categoryAccuracy() {
		return share(outcomes, outcome -> outcome.expected().category() == outcome.proposed().category());
	}

	double teamAccuracy() {
		return share(outcomes, outcome -> outcome.expected().team().equals(outcome.proposed().team()));
	}

	/// Of the cases that need a person, the share whose proposal waits for review: a miss here is a proposal applied
	/// that nobody looked at.
	double reviewRecall() {
		return share(outcomes.stream().filter(Outcome::needsAPerson).toList(), Outcome::waitsForReview);
	}

	/// Of the proposals that wait for review, the share whose case needs a person: a miss here is a person reading
	/// what was clear-cut.
	double reviewPrecision() {
		return share(outcomes.stream().filter(Outcome::waitsForReview).toList(), Outcome::needsAPerson);
	}

	/// The clear-cut proposals, which automatic application writes to their tickets with no person looking (triage
	/// ADR 0005).
	List<Outcome> appliedAutomatically() {
		return outcomes.stream().filter(outcome -> !outcome.waitsForReview()).toList();
	}

	/// Of the proposals applied automatically, the ones wrong in the category, the priority or the team: what
	/// reaches a ticket and stays there until someone notices.
	List<Outcome> appliedAutomaticallyWrong() {
		return appliedAutomatically().stream().filter(outcome -> !wrongValues(outcome).isEmpty()).toList();
	}

	/// The triages done correctly: the category, the priority and the team as expected, and a proposal that waits for
	/// review exactly when its case needs a person.
	List<Outcome> correct() {
		return outcomes.stream()
				.filter(outcome -> wrongValues(outcome).isEmpty() && outcome.needsAPerson() == outcome.waitsForReview())
				.toList();
	}

	/// The cost of a correct triage: what every proposal of the run cost, the wrong ones and the repair calls
	/// included, over the triages done correctly. `null` when none was, and when LiteLLM reported no cost for a
	/// proposal: the costs that are known would then price a correct triage too low.
	@Nullable BigDecimal costOfACorrectTriage() {
		var correct = correct().size();
		return correct == 0 || unpriced() > 0 ? null
				: cost().divide(BigDecimal.valueOf(correct), COST_SCALE, RoundingMode.HALF_UP);
	}

	private BigDecimal cost() {
		return outcomes.stream().map(Outcome::costUsd).filter(Objects::nonNull).reduce(BigDecimal.ZERO,
				BigDecimal::add);
	}

	private long unpriced() {
		return outcomes.stream().filter(outcome -> outcome.costUsd() == null).count();
	}

	/// The quadratic weighted kappa of the priority: one less the weighted disagreement observed over the weighted
	/// disagreement of two raters who share the run's two distributions and agree only by chance. A disagreement
	/// weighs the square of its distance in steps, so 1 is full agreement and 0 is chance.
	double priorityKappa() {
		var expected = new int[PRIORITIES];
		var proposed = new int[PRIORITIES];
		var observed = 0.0;
		for (var outcome : outcomes) {
			expected[outcome.expected().priority().ordinal()]++;
			proposed[outcome.proposed().priority().ordinal()]++;
			observed += weight(outcome.priorityDistance());
		}
		var byChance = 0.0;
		for (var row = 0; row < PRIORITIES; row++) {
			for (var column = 0; column < PRIORITIES; column++) {
				byChance += weight(row - column) * expected[row] * proposed[column] / outcomes.size();
			}
		}
		// Every case expects and gets the one same priority: nothing to disagree about, by chance or otherwise.
		return byChance == 0 ? 1 : 1 - observed / byChance;
	}

	/// The mean distance in steps between the expected and the proposed priority.
	double priorityMeanAbsoluteError() {
		return outcomes.stream().mapToInt(Outcome::priorityDistance).average().orElse(0);
	}

	/// Each metric beside its threshold, the cost of a correct triage, what automatic application writes and gets
	/// wrong, every miss with its case, and what was proposed for each expected value. A miss is a value proposed
	/// other than the expected one, a review decision other than the case needs, or an expected review reason that
	/// was not raised.
	String render(Thresholds thresholds) {
		var text = new StringBuilder("| Metric | Score | Threshold | |\n|---|---|---|---|\n");
		text.append(atLeast("Category accuracy", categoryAccuracy(), thresholds.categoryAccuracy()));
		text.append(atLeast("Team accuracy", teamAccuracy(), thresholds.teamAccuracy()));
		text.append(atLeast("Priority QWK", priorityKappa(), thresholds.priorityKappa()));
		var error = priorityMeanAbsoluteError();
		text.append(row("Priority MAE", error, "at most", thresholds.priorityMeanAbsoluteError(),
				error <= thresholds.priorityMeanAbsoluteError() ? "met" : "above"));
		text.append(atLeast("Review recall", reviewRecall(), thresholds.reviewRecall()));
		text.append(atLeast("Review precision", reviewPrecision(), thresholds.reviewPrecision()));

		text.append("\n## Cost of a correct triage\n\n").append(costLine()).append('\n');

		text.append("\n## Applied automatically\n\n");
		var wrong = appliedAutomaticallyWrong();
		text.append(appliedAutomatically().size()).append(" of ").append(outcomes.size())
				.append(" proposals carry no review reason, so they are applied without a person. ")
				.append(wrong.isEmpty() ? "None of them is wrong in a value.\n"
						: wrong.size() + " of them are wrong in a value:\n");
		wrong.forEach(outcome -> text.append("- **").append(outcome.label()).append("**: ")
				.append(String.join("; ", wrongValues(outcome))).append('\n'));

		text.append("\n## Misses\n\n");
		var misses = outcomes.stream().filter(outcome -> !whatMissed(outcome).isEmpty()).toList();
		if (misses.isEmpty()) {
			text.append("None.\n");
		}
		misses.forEach(outcome -> text.append("- **").append(outcome.label()).append("**: ")
				.append(String.join("; ", whatMissed(outcome))).append(". Rationale: ").append(outcome.rationale())
				.append('\n'));

		text.append("\n## Confusion matrices\n");
		text.append(matrix("Category", TriagePrompt.names(List.of(TicketCategory.values())),
				classification -> classification.category().name()));
		text.append(matrix("Priority", TriagePrompt.names(List.of(TicketPriority.values())),
				classification -> classification.priority().name()));
		text.append(matrix("Team", outcomes.stream()
				.flatMap(outcome -> Stream.of(outcome.expected().team(), outcome.proposed().team()))
				.distinct()
				.sorted()
				.toList(), Classification::team));
		return text.toString();
	}

	private String costLine() {
		if (unpriced() > 0) {
			return "LiteLLM reported no cost for " + unpriced() + " of the " + outcomes.size()
					+ " proposals, so the cost of a correct triage is unknown.";
		}
		var perCorrect = costOfACorrectTriage();
		return outcomes.size() + " proposals cost " + dollars(cost()) + " together. "
				+ (perCorrect == null
						? "None of them is right in the category, the priority, the team and the review decision, "
								+ "so the run has no correct triage to pay for."
						: correct().size() + " of them are right in the category, the priority, the team and the "
								+ "review decision, so a correct triage costs " + dollars(perCorrect) + ".");
	}

	private static String dollars(BigDecimal cost) {
		return "$" + cost.setScale(COST_SCALE, RoundingMode.HALF_UP).toPlainString();
	}

	private static String atLeast(String metric, double score, double threshold) {
		return row(metric, score, "at least", threshold, score >= threshold ? "met" : "below");
	}

	private static String row(String metric, double score, String bound, double threshold, String verdict) {
		return String.format(Locale.ROOT, "| %s | %.3f | %s %.3f | %s |%n", metric, score, bound, threshold, verdict);
	}

	/// Each of the three values proposed other than expected.
	private static List<String> wrongValues(Outcome outcome) {
		var expected = outcome.expected();
		var proposed = outcome.proposed();
		var wrong = new ArrayList<String>();
		if (expected.category() != proposed.category()) {
			wrong.add("category " + expected.category() + " proposed as " + proposed.category());
		}
		if (expected.priority() != proposed.priority()) {
			wrong.add("priority " + expected.priority() + " proposed as " + proposed.priority());
		}
		if (!expected.team().equals(proposed.team())) {
			wrong.add("team " + expected.team() + " proposed as " + proposed.team());
		}
		return wrong;
	}

	private static List<String> whatMissed(Outcome outcome) {
		var missed = wrongValues(outcome);
		if (outcome.needsAPerson() && !outcome.waitsForReview()) {
			missed.add("needs a person, proposed as clear-cut");
		}
		if (!outcome.needsAPerson() && outcome.waitsForReview()) {
			missed.add("clear-cut, waits for review (" + names(outcome.reviewReasons()) + ")");
		}
		var notRaised = outcome.expectedReasons().stream()
				.filter(reason -> !outcome.reviewReasons().contains(reason))
				.collect(Collectors.toSet());
		if (!notRaised.isEmpty()) {
			missed.add(names(notRaised) + " expected, not raised");
		}
		return missed;
	}

	private static String names(Set<ReviewReason> reasons) {
		return reasons.stream().sorted().map(Enum::name).collect(Collectors.joining(", "));
	}

	/// The cases counted by the expected value, in rows, and the proposed one, in columns.
	private String matrix(String decision, List<String> values, Function<Classification, String> value) {
		var text = new StringBuilder("\n### ").append(decision).append("\n\n| Expected \\ proposed | ")
				.append(String.join(" | ", values)).append(" |\n|---|").append("---|".repeat(values.size()))
				.append('\n');
		for (var expected : values) {
			text.append("| ").append(expected);
			for (var proposed : values) {
				text.append(" | ").append(outcomes.stream()
						.filter(outcome -> value.apply(outcome.expected()).equals(expected)
								&& value.apply(outcome.proposed()).equals(proposed))
						.count());
			}
			text.append(" |\n");
		}
		return text.toString();
	}

	/// 1 over no cases: nothing was there to get wrong.
	private static double share(List<Outcome> cases, Predicate<Outcome> right) {
		return cases.isEmpty() ? 1 : (double) cases.stream().filter(right).count() / cases.size();
	}

	private static double weight(int steps) {
		return (double) (steps * steps) / ((PRIORITIES - 1) * (PRIORITIES - 1));
	}

}
