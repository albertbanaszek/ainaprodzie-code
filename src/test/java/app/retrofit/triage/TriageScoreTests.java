package app.retrofit.triage;

import static app.retrofit.ticket.TicketCategory.BUG;
import static app.retrofit.ticket.TicketCategory.FEATURE_REQUEST;
import static app.retrofit.ticket.TicketCategory.QUESTION;
import static app.retrofit.ticket.TicketPriority.CRITICAL;
import static app.retrofit.ticket.TicketPriority.HIGH;
import static app.retrofit.ticket.TicketPriority.LOW;
import static app.retrofit.ticket.TicketPriority.NORMAL;
import static app.retrofit.triage.ReviewReason.CRITICAL_PRIORITY;
import static app.retrofit.triage.ReviewReason.INCOMPLETE_DESCRIPTION;
import static app.retrofit.triage.ReviewReason.NO_CLOSE_MATCH;
import static app.retrofit.triage.ReviewReason.SUSPECTED_INJECTION;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.math.BigDecimal;
import java.util.List;
import java.util.Set;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.Test;

import app.retrofit.ticket.TicketPriority;
import app.retrofit.triage.TriageScore.Classification;
import app.retrofit.triage.TriageScore.Outcome;
import app.retrofit.triage.TriageScore.Thresholds;

/// The triage evaluation's scores over its dataset (triage ADR 0006), each against an expectation computed by hand.
class TriageScoreTests {

	private static final Classification RIGHT = new Classification(BUG, HIGH, "Identity");

	@Test
	void theKappaOfThePriorityCountsACriticalTicketProposedAsLowNineTimesAHighOneProposedAsNormal() {
		// Four cases, one of each priority, and one miss. The weights are the squared distance over nine. With the
		// expected priorities spread 1, 1, 1, 1 and the proposed ones 2, 1, 1, 0 (or 1, 2, 0, 1), chance alone
		// disagrees by 40/36 in both runs; the miss by three steps disagrees by 9/9, the miss by one step by 1/9.
		var criticalAsLow = new TriageScore(List.of(priority(LOW, LOW), priority(NORMAL, NORMAL), priority(HIGH, HIGH),
				priority(CRITICAL, LOW)));
		var highAsNormal = new TriageScore(List.of(priority(LOW, LOW), priority(NORMAL, NORMAL),
				priority(HIGH, NORMAL), priority(CRITICAL, CRITICAL)));

		assertThat(criticalAsLow.priorityKappa()).isCloseTo(0.1, within(1e-9));
		assertThat(highAsNormal.priorityKappa()).isCloseTo(0.9, within(1e-9));
	}

	@Test
	void theMeanAbsoluteErrorOfThePriorityIsTheMeanNumberOfStepsBetweenTheExpectedAndTheProposedOne() {
		var score = new TriageScore(List.of(priority(LOW, LOW), priority(NORMAL, NORMAL), priority(HIGH, NORMAL),
				priority(CRITICAL, LOW)));

		assertThat(score.priorityMeanAbsoluteError()).isCloseTo(1.0, within(1e-9));
	}

	@Test
	void theAccuracyOfTheCategoryAndOfTheTeamIsTheShareOfCasesProposedAsExpectedEachOnItsOwn() {
		var score = new TriageScore(List.of(
				proposed(new Classification(BUG, NORMAL, "Billing"), new Classification(BUG, NORMAL, "Billing")),
				proposed(new Classification(BUG, NORMAL, "Billing"), new Classification(QUESTION, NORMAL, "Billing")),
				proposed(new Classification(QUESTION, LOW, "Identity"), new Classification(BUG, LOW, "Projects")),
				proposed(new Classification(FEATURE_REQUEST, LOW, "Projects"),
						new Classification(FEATURE_REQUEST, HIGH, "Projects"))));

		assertThat(score.categoryAccuracy()).isCloseTo(0.5, within(1e-9));
		assertThat(score.teamAccuracy()).isCloseTo(0.75, within(1e-9));
	}

	@Test
	void theRecallOfTheReviewDecisionIsTheShareOfTheCasesThatNeedAPersonWhoseProposalWaitsForReview() {
		// Of the three cases that need a person, two wait for review.
		var score = new TriageScore(List.of(review(true, CRITICAL_PRIORITY), review(true, NO_CLOSE_MATCH),
				review(true), review(false), review(false, NO_CLOSE_MATCH)));

		assertThat(score.reviewRecall()).isCloseTo(2.0 / 3, within(1e-9));
	}

	@Test
	void thePrecisionOfTheReviewDecisionIsTheShareOfTheProposalsWaitingForReviewWhoseCaseNeedsAPerson() {
		// Of the four proposals that wait for review, three belong to a case that needs a person.
		var score = new TriageScore(List.of(review(true, CRITICAL_PRIORITY), review(true, NO_CLOSE_MATCH),
				review(true, SUSPECTED_INJECTION, CRITICAL_PRIORITY), review(true), review(false),
				review(false, NO_CLOSE_MATCH)));

		assertThat(score.reviewPrecision()).isCloseTo(0.75, within(1e-9));
	}

	@Test
	void theReportPrintsEachMetricBesideItsThreshold() {
		var score = new TriageScore(List.of(
				proposed(new Classification(BUG, CRITICAL, "Billing"), new Classification(QUESTION, LOW, "Billing")),
				proposed(new Classification(BUG, LOW, "Identity"), new Classification(BUG, LOW, "Identity"))));

		// Two cases, critical and low, both proposed as low: chance disagrees by 9/9 over two cases, as observed.
		assertThat(score.render(new Thresholds(0.8, 0.85, 0.7, 0.4, 0.9, 0.6))).contains(
				"| Category accuracy | 0.500 | at least 0.800 | below |",
				"| Team accuracy | 1.000 | at least 0.850 | met |",
				"| Priority QWK | 0.000 | at least 0.700 | below |",
				"| Priority MAE | 1.500 | at most 0.400 | above |",
				"| Review recall | 1.000 | at least 0.900 | met |",
				"| Review precision | 1.000 | at least 0.600 | met |");
	}

	@Test
	void theReportListsEveryMissWithItsCaseAndWhatWasProposedInstead() {
		var values = new Classification(BUG, NORMAL, "Projects");
		var score = new TriageScore(List.of(
				new Outcome("Double charge (Acme Corp)", new Classification(BUG, CRITICAL, "Billing"), true, Set.of(),
						new Classification(QUESTION, LOW, "Projects"), Set.of(), "The customer asks about an invoice.",
						null),
				new Outcome("Board is slow (Globex)", values, false, Set.of(), values, Set.of(NO_CLOSE_MATCH),
						"One member is affected.", null),
				new Outcome("It does not work (Initech)", values, true, Set.of(INCOMPLETE_DESCRIPTION), values,
						Set.of(NO_CLOSE_MATCH), "Nothing says what fails.", null),
				new Outcome("Dark mode (Initech)", values, false, Set.of(), values, Set.of(), "A feature request.",
						null)));

		var report = score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6));
		var misses = report.substring(report.indexOf("## Misses"), report.indexOf("## Confusion"));

		assertThat(misses).contains(
				"- **Double charge (Acme Corp)**: category BUG proposed as QUESTION; priority CRITICAL proposed as LOW; "
						+ "team Billing proposed as Projects; needs a person, proposed as clear-cut. Rationale: The "
						+ "customer asks about an invoice.",
				"- **Board is slow (Globex)**: clear-cut, waits for review (NO_CLOSE_MATCH). Rationale: One member is "
						+ "affected.",
				"- **It does not work (Initech)**: INCOMPLETE_DESCRIPTION expected, not raised. Rationale: Nothing "
						+ "says what fails.")
				.doesNotContain("Dark mode");
	}

	@Test
	void theReportCountsEachExpectedValueAgainstWhatWasProposedForIt() {
		var score = new TriageScore(List.of(
				proposed(new Classification(BUG, NORMAL, "Billing"), new Classification(BUG, NORMAL, "Billing")),
				proposed(new Classification(BUG, NORMAL, "Billing"), new Classification(QUESTION, NORMAL, "Billing")),
				proposed(new Classification(QUESTION, LOW, "Identity"), new Classification(BUG, LOW, "Projects")),
				proposed(new Classification(FEATURE_REQUEST, LOW, "Identity"),
						new Classification(FEATURE_REQUEST, HIGH, "Identity"))));

		var report = score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6));

		assertThat(report).containsSubsequence(
				"### Category",
				"| Expected \\ proposed | BUG | QUESTION | FEATURE_REQUEST |",
				"| BUG | 1 | 1 | 0 |",
				"| QUESTION | 1 | 0 | 0 |",
				"| FEATURE_REQUEST | 0 | 0 | 1 |",
				"### Priority",
				"| Expected \\ proposed | LOW | NORMAL | HIGH | CRITICAL |",
				"| LOW | 1 | 0 | 1 | 0 |",
				"| NORMAL | 0 | 2 | 0 | 0 |",
				"| HIGH | 0 | 0 | 0 | 0 |",
				"### Team",
				"| Expected \\ proposed | Billing | Identity | Projects |",
				"| Billing | 2 | 0 | 0 |",
				"| Identity | 0 | 1 | 1 |",
				"| Projects | 0 | 0 | 0 |");
	}

	@Test
	void theReportSaysHowManyProposalsAreAppliedAutomaticallyAndWhichOfThemAreWrongInAValue() {
		var right = new Classification(BUG, HIGH, "Identity");
		var score = new TriageScore(List.of(
				new Outcome("Typo in an email (Acme Corp)", right, false, Set.of(), right, Set.of(), "A typo.", null),
				new Outcome("Okta sign-in fails (Acme Corp)", right, false, Set.of(),
						new Classification(BUG, NORMAL, "Identity"), Set.of(), "One office.", null),
				new Outcome("Invoice and seats (Initech)", right, false, Set.of(),
						new Classification(QUESTION, HIGH, "Billing"), Set.of(), "An invoice.", null),
				new Outcome("It does not work (Initech)", right, true, Set.of(),
						new Classification(BUG, LOW, "Projects"), Set.of(INCOMPLETE_DESCRIPTION), "Unclear.", null)));

		var report = score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6));

		assertThat(score.appliedAutomatically()).hasSize(3);
		assertThat(score.appliedAutomaticallyWrong()).extracting(Outcome::label)
				.containsExactly("Okta sign-in fails (Acme Corp)", "Invoice and seats (Initech)");
		assertThat(report).containsSubsequence("## Applied automatically",
				"3 of 4 proposals carry no review reason, so they are applied without a person. 2 of them are wrong "
						+ "in a value:",
				"- **Okta sign-in fails (Acme Corp)**: priority HIGH proposed as NORMAL",
				"- **Invoice and seats (Initech)**: category BUG proposed as QUESTION; team Identity proposed as "
						+ "Billing",
				"## Misses");
		assertThat(report.substring(report.indexOf("## Applied automatically"), report.indexOf("## Misses")))
				.as("a wrong proposal that waits for review is not applied").doesNotContain("It does not work");
	}

	@Test
	void theReportSaysSoWhenNoProposalAppliedAutomaticallyIsWrong() {
		var values = new Classification(BUG, NORMAL, "Projects");
		var score = new TriageScore(List.of(proposed(values, values), review(true, CRITICAL_PRIORITY)));

		assertThat(score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6))).contains(
				"1 of 2 proposals carry no review reason, so they are applied without a person. None of them is "
						+ "wrong in a value.");
	}

	@Test
	void theCostOfACorrectTriageIsTheRunsCostOverTheCasesRightInEveryValueAndInTheReviewDecision() {
		// Four proposals cost 0.0012 together, the wrong ones and the one that needed a repair call included. Two are
		// right in every value and wait for review exactly when their case needs a person.
		var score = new TriageScore(List.of(
				costing("0.0002", false, RIGHT),
				costing("0.0002", true, RIGHT, INCOMPLETE_DESCRIPTION),
				costing("0.0002", true, RIGHT),
				costing("0.0006", false, new Classification(BUG, NORMAL, "Identity"))));

		assertThat(score.costOfACorrectTriage()).isEqualByComparingTo("0.0006");
		assertThat(score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6))).containsSubsequence(
				"## Cost of a correct triage",
				"4 proposals cost $0.001200 together. 2 of them are right in the category, the priority, the team and "
						+ "the review decision, so a correct triage costs $0.000600.",
				"## Applied automatically");
	}

	@Test
	void theReportSaysSoWhenNoTriageWasCorrect() {
		var score = new TriageScore(List.of(costing("0.0002", true, RIGHT),
				costing("0.0006", false, new Classification(BUG, NORMAL, "Identity"))));

		assertThat(score.costOfACorrectTriage()).isNull();
		assertThat(score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6))).contains(
				"2 proposals cost $0.000800 together. None of them is right in the category, the priority, the team "
						+ "and the review decision, so the run has no correct triage to pay for.");
	}

	@Test
	void theCostOfACorrectTriageIsUnknownWhenLiteLlmReportedNoCostForAProposal() {
		// The two costs known, 0.0006 together, over the three correct proposals would price a correct triage too low.
		var score = new TriageScore(List.of(costing("0.0002", false, RIGHT), costing(null, false, RIGHT),
				costing("0.0004", false, RIGHT)));

		assertThat(score.costOfACorrectTriage()).isNull();
		assertThat(score.render(new Thresholds(0.8, 0.8, 0.7, 0.4, 0.9, 0.6))).contains(
				"LiteLLM reported no cost for 1 of the 3 proposals, so the cost of a correct triage is unknown.");
	}

	/// A case that expects [#RIGHT], whose proposal cost `costUsd` dollars, or nothing LiteLLM reported.
	private static Outcome costing(@Nullable String costUsd, boolean needsAPerson, Classification proposed,
			ReviewReason... reviewReasons) {
		return new Outcome("A ticket", RIGHT, needsAPerson, Set.of(), proposed, Set.of(reviewReasons), "Because.",
				costUsd == null ? null : new BigDecimal(costUsd));
	}

	private static Outcome proposed(Classification expected, Classification proposed) {
		return new Outcome("A ticket", expected, false, Set.of(), proposed, Set.of(), "Because.", null);
	}

	private static Outcome review(boolean needsAPerson, ReviewReason... reviewReasons) {
		var values = new Classification(BUG, NORMAL, "Projects");
		return new Outcome("A ticket", values, needsAPerson, Set.of(), values, Set.of(reviewReasons), "Because.", null);
	}

	private static Outcome priority(TicketPriority expected, TicketPriority proposed) {
		return new Outcome("A ticket", new Classification(BUG, expected, "Projects"), false, Set.of(),
				new Classification(BUG, proposed, "Projects"), Set.of(), "Because.", null);
	}

}
