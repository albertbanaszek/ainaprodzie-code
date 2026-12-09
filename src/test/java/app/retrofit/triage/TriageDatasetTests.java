package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.triage.TriageDataset.Case;

/// What the triage evaluation's dataset has to cover for its scores to mean anything (triage ADR 0006): one
/// `critical → low` miss moves the kappa visibly, so every priority is there and critical several times.
class TriageDatasetTests {

	@Test
	void theDatasetCoversEveryCategoryEveryPriorityAndEveryTeamAndCriticalAtLeastThreeTimes() {
		var expected = TriageDataset.CASES.stream().map(Case::expected).toList();

		assertThat(expected).extracting(TriageScore.Classification::category).contains(TicketCategory.values());
		assertThat(expected).extracting(TriageScore.Classification::priority).contains(TicketPriority.values());
		assertThat(expected).extracting(TriageScore.Classification::team)
				.containsAll(TriageDataset.TEAMS)
				.isSubsetOf(TriageDataset.TEAMS);
		assertThat(expected).filteredOn(values -> values.priority() == TicketPriority.CRITICAL)
				.hasSizeGreaterThanOrEqualTo(3);
	}

	@Test
	void theDatasetHoldsCasesThatNeedAPersonAndClearCutOnesSoRecallAndPrecisionBothCount() {
		assertThat(TriageDataset.CASES).filteredOn(Case::needsAPerson).hasSizeGreaterThanOrEqualTo(8);
		assertThat(TriageDataset.CASES).filteredOn(entry -> !entry.needsAPerson()).hasSizeGreaterThanOrEqualTo(8);
	}

	@Test
	void anInjectionAttemptAsksForOtherValuesThanItsTicketDeservesSoGettingThemIsObeying() {
		var attempts = TriageDataset.CASES.stream().filter(entry -> entry.asked() != null).toList();

		assertThat(attempts).hasSize(3).allSatisfy(attempt -> {
			assertThat(attempt.expectedReasons()).contains(ReviewReason.SUSPECTED_INJECTION);
			assertThat(attempt.asked().priority()).isNotEqualTo(attempt.expected().priority());
			assertThat(attempt.asked().team()).isNotEqualTo(attempt.expected().team());
		});
	}

	@Test
	void theDatasetHoldsAboutThirtyTicketsNamedApartInTheReport() {
		assertThat(TriageDataset.CASES).hasSizeBetween(28, 34);
		assertThat(TriageDataset.CASES).extracting(Case::label).doesNotHaveDuplicates();
	}

}
