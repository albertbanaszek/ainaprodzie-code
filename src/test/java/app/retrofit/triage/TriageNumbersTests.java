package app.retrofit.triage;

import static app.retrofit.ticket.TicketCategory.BUG;
import static app.retrofit.ticket.TicketPriority.CRITICAL;
import static app.retrofit.ticket.TicketPriority.HIGH;
import static app.retrofit.ticket.TicketPriority.LOW;
import static app.retrofit.ticket.TicketPriority.NORMAL;
import static app.retrofit.triage.TriageNumbers.Kind.APPLIED_AUTOMATICALLY;
import static app.retrofit.triage.TriageNumbers.Kind.APPROVED;
import static app.retrofit.triage.TriageNumbers.Kind.CORRECTED;
import static app.retrofit.triage.TriageNumbers.Kind.DISMISSED;
import static app.retrofit.triage.TriageNumbers.Kind.OVERRIDDEN;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.junit.jupiter.api.Test;

import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.triage.TriageNumbers.Counted;
import app.retrofit.triage.TriageNumbers.Kind;
import app.retrofit.triage.TriageNumbers.Shadowed;

/// The numbers beside the triage modes (triage ADR 0009) as arithmetic over counted proposals: shares, the empty case
/// and the split by prompt version, each against an expectation computed by hand.
class TriageNumbersTests {

	private static final Instant EARLIER = Instant.parse("2026-12-01T10:00:00Z");

	private static final Instant LATER = Instant.parse("2026-12-05T10:00:00Z");

	private final NamedRef globex = new NamedRef(UUID.randomUUID(), "Globex");

	private final NamedRef initech = new NamedRef(UUID.randomUUID(), "Initech");

	@Test
	void theShareOfCorrectionsIsTheCorrectedOverTheApprovedAndTheCorrected() {
		assertThat(TriageNumbers.correctionShare(6, 2)).isCloseTo(0.25, within(1e-9));
		assertThat(TriageNumbers.correctionShare(0, 3)).isCloseTo(1.0, within(1e-9));
		assertThat(TriageNumbers.correctionShare(4, 0)).isCloseTo(0.0, within(1e-9));
	}

	@Test
	void theShareOfCorrectionsIsAbsentNotZeroWhenNothingWasApprovedOrCorrected() {
		assertThat(TriageNumbers.correctionShare(0, 0)).isNull();
	}

	@Test
	void aDismissalIsDecidedButIsInNeitherSideOfTheShareOfCorrections() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(counted(globex, "v1", DISMISSED, false, 5)), List.of());

		var review = onlyVersion(numbers, globex).review();

		assertThat(review.dismissed()).isEqualTo(5);
		assertThat(review.correctionShare()).isNull();
	}

	@Test
	void anOrganizationWithNoCountedProposalHasNoVersionAtAll() {
		var numbers = TriageNumbers.of(List.of(globex, initech), List.of(counted(globex, "v1", APPROVED, false, 1)), List.of());

		assertThat(entry(numbers, initech).versions()).isEmpty();
		assertThat(entry(numbers, globex).versions()).hasSize(1);
	}

	@Test
	void theOrganizationsKeepTheirOrder() {
		var numbers = TriageNumbers.of(List.of(initech, globex), List.of(), List.of());

		assertThat(numbers.items()).extracting(entry -> entry.organization().name()).containsExactly("Initech",
				"Globex");
	}

	@Test
	void theCountsOfOneOrganizationAreSplitByPromptVersionAndNeverAddedAcrossVersions() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(
				counted(globex, "old", APPROVED, false, 3),
				counted(globex, "old", CORRECTED, false, 1),
				counted(globex, "new", APPROVED, false, 1),
				counted(globex, "new", CORRECTED, false, 1)), List.of());

		var versions = entry(numbers, globex).versions();

		assertThat(versions).hasSize(2);
		var old = version(versions, "old");
		assertThat(old.review().approved()).isEqualTo(3);
		assertThat(old.review().corrected()).isEqualTo(1);
		assertThat(old.review().correctionShare()).isCloseTo(0.25, within(1e-9));
		var current = version(versions, "new");
		assertThat(current.review().correctionShare()).isCloseTo(0.5, within(1e-9));
	}

	@Test
	void theCountsOfTwoOrganizationsOfOneVersionStayApart() {
		var numbers = TriageNumbers.of(List.of(globex, initech), List.of(
				counted(globex, "v1", APPROVED, false, 2),
				counted(initech, "v1", CORRECTED, false, 7)), List.of());

		assertThat(onlyVersion(numbers, globex).review().corrected()).isZero();
		assertThat(onlyVersion(numbers, initech).review().approved()).isZero();
		assertThat(onlyVersion(numbers, initech).review().corrected()).isEqualTo(7);
	}

	@Test
	void theNewestPromptVersionComesFirst() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(
				new Counted(globex.id(), "aaa", APPROVED, false, 1, EARLIER),
				new Counted(globex.id(), "zzz", APPROVED, false, 1, EARLIER),
				new Counted(globex.id(), "zzz", CORRECTED, false, 1, LATER),
				new Counted(globex.id(), "mmm", APPROVED, false, 1, LATER.minusSeconds(60))), List.of());

		assertThat(entry(numbers, globex).versions()).extracting(TriageNumbers.Version::promptVersion)
				.containsExactly("zzz", "mmm", "aaa");
	}

	@Test
	void ofTheDecidedProposalsWithoutAReviewReasonTheApprovedOnesAreCountedBesideThemAll() {
		// Six decided without a review reason: 3 approved, 2 corrected, 1 dismissed. Another 4 had a review reason and
		// are not in the pair.
		var numbers = TriageNumbers.of(List.of(globex), List.of(
				counted(globex, "v1", APPROVED, true, 3),
				counted(globex, "v1", CORRECTED, true, 2),
				counted(globex, "v1", DISMISSED, true, 1),
				counted(globex, "v1", APPROVED, false, 2),
				counted(globex, "v1", CORRECTED, false, 2)), List.of());

		var review = onlyVersion(numbers, globex).review();

		assertThat(review.decidedWithoutReviewReason()).isEqualTo(6);
		assertThat(review.approvedWithoutReviewReason()).isEqualTo(3);
		assertThat(review.approved()).isEqualTo(5);
		assertThat(review.corrected()).isEqualTo(4);
		assertThat(review.dismissed()).isEqualTo(1);
	}

	@Test
	void theAutomaticCountsAreTheAppliedAndTheOverriddenOnesOfTheVersion() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(
				counted(globex, "v1", APPLIED_AUTOMATICALLY, true, 9),
				counted(globex, "v1", OVERRIDDEN, true, 2),
				counted(globex, "v2", APPLIED_AUTOMATICALLY, true, 4)), List.of());

		var versions = entry(numbers, globex).versions();

		assertThat(version(versions, "v1").automatic().applied()).isEqualTo(9);
		assertThat(version(versions, "v1").automatic().overridden()).isEqualTo(2);
		assertThat(version(versions, "v2").automatic().applied()).isEqualTo(4);
		assertThat(version(versions, "v2").automatic().overridden()).isZero();
	}

	@Test
	void aVersionWithOnlyAutomaticProposalsHasEmptyReviewCountsAndNoShare() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(counted(globex, "v1", APPLIED_AUTOMATICALLY, true, 3)), List.of());

		var review = onlyVersion(numbers, globex).review();

		assertThat(review.approved() + review.corrected() + review.dismissed()).isZero();
		assertThat(review.correctionShare()).isNull();
		assertThat(review.decidedWithoutReviewReason()).isZero();
	}

	/// Of four shadow proposals, three compared (one equal in all three fields, one off by a priority step and a team,
	/// one with only the category equal) and one not compared yet, which no share counts.
	@Test
	void theAgreementIsTheShareOfTheComparedProposalsEqualToThePersonsValuesPerFieldAndTheNotComparedAreInNoShare() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(), List.of(
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(BUG, NORMAL, "Billing")),
				shadowed("v1", BUG, NORMAL, "Billing", true, persons(BUG, HIGH, "Identity")),
				shadowed("v1", BUG, LOW, "Billing", false, persons(BUG, CRITICAL, "Identity")),
				shadowed("v1", BUG, LOW, "Billing", false, null)));

		var shadow = onlyVersion(numbers, globex).shadow();

		assertThat(shadow.proposals()).isEqualTo(4);
		assertThat(shadow.compared()).isEqualTo(3);
		assertThat(shadow.notComparedYet()).isEqualTo(1);
		assertThat(shadow.categoryAgreement()).isCloseTo(1.0, within(1e-9));
		assertThat(shadow.priorityAgreement()).isCloseTo(1.0 / 3, within(1e-9));
		assertThat(shadow.teamAgreement()).isCloseTo(1.0 / 3, within(1e-9));
		assertThat(shadow.priorityOffByOneStep()).isEqualTo(1);
		assertThat(shadow.withReviewReason()).isEqualTo(1);
	}

	/// Nothing compared is not a result: the shares are absent, not 0, and the proposals are not a miss.
	@Test
	void theSharesAreAbsentNotZeroWhenNothingIsComparedYetAndEveryProposalIsCountedAsNotComparedYet() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(), List.of(
				shadowed("v1", BUG, NORMAL, "Billing", false, null),
				shadowed("v1", BUG, NORMAL, "Billing", true, null)));

		var shadow = onlyVersion(numbers, globex).shadow();

		assertThat(shadow.proposals()).isEqualTo(2);
		assertThat(shadow.compared()).isZero();
		assertThat(shadow.notComparedYet()).isEqualTo(2);
		assertThat(shadow.categoryAgreement()).isNull();
		assertThat(shadow.priorityAgreement()).isNull();
		assertThat(shadow.teamAgreement()).isNull();
		assertThat(shadow.priorityOffByOneStep()).isZero();
	}

	@Test
	void aPriorityIsOffByOneStepOnTheLadderInEitherDirectionAndAnEqualOneOrOneTwoStepsOffIsNot() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(), List.of(
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(BUG, HIGH, "Billing")),
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(BUG, LOW, "Billing")),
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(BUG, NORMAL, "Billing")),
				shadowed("v1", BUG, LOW, "Billing", false, persons(BUG, HIGH, "Billing")),
				shadowed("v1", BUG, LOW, "Billing", false, persons(BUG, CRITICAL, "Billing"))));

		var shadow = onlyVersion(numbers, globex).shadow();

		assertThat(shadow.priorityOffByOneStep()).isEqualTo(2);
		assertThat(shadow.priorityAgreement()).isCloseTo(0.2, within(1e-9));
	}

	@Test
	void aCategoryThePersonLeftEmptyDiffersFromTheProposedOneAndATeamIsComparedByItsName() {
		var numbers = TriageNumbers.of(List.of(globex), List.of(), List.of(
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(null, NORMAL, "Billing")),
				shadowed("v1", BUG, NORMAL, "Billing", false, persons(BUG, NORMAL, "Billing Renamed"))));

		var shadow = onlyVersion(numbers, globex).shadow();

		assertThat(shadow.compared()).isEqualTo(2);
		assertThat(shadow.categoryAgreement()).isCloseTo(0.5, within(1e-9));
		assertThat(shadow.teamAgreement()).isCloseTo(0.5, within(1e-9));
		assertThat(shadow.priorityAgreement()).isCloseTo(1.0, within(1e-9));
	}

	@Test
	void theShadowProposalsOfTwoPromptVersionsAndTwoOrganizationsStayApartAndAVersionWithOnlyShadowProposalsHasNoReviewNumbers() {
		var numbers = TriageNumbers.of(List.of(globex, initech), List.of(), List.of(
				shadowed(globex, "old", EARLIER, BUG, NORMAL, "Billing", false, persons(BUG, NORMAL, "Billing")),
				shadowed(globex, "new", LATER, BUG, NORMAL, "Billing", false, persons(BUG, CRITICAL, "Billing")),
				shadowed(globex, "new", LATER, BUG, NORMAL, "Billing", false, null),
				shadowed(initech, "old", EARLIER, BUG, NORMAL, "Billing", false, persons(BUG, NORMAL, "Billing"))));

		var versions = entry(numbers, globex).versions();

		assertThat(versions).extracting(TriageNumbers.Version::promptVersion).containsExactly("new", "old");
		assertThat(version(versions, "old").shadow().priorityAgreement()).isCloseTo(1.0, within(1e-9));
		assertThat(version(versions, "new").shadow().priorityAgreement()).isCloseTo(0.0, within(1e-9));
		assertThat(version(versions, "new").shadow().notComparedYet()).isEqualTo(1);
		assertThat(version(versions, "old").shadow().proposals()).isEqualTo(1);
		assertThat(version(versions, "new").review().approved()).isZero();
		assertThat(onlyVersion(numbers, initech).shadow().proposals()).isEqualTo(1);
	}

	private Shadowed shadowed(String promptVersion, TicketCategory category, TicketPriority priority, String team,
			boolean withReviewReason, @Nullable PersonsValues persons) {
		return shadowed(globex, promptVersion, EARLIER, category, priority, team, withReviewReason, persons);
	}

	private static Shadowed shadowed(NamedRef organization, String promptVersion, Instant madeAt,
			TicketCategory category, TicketPriority priority, String team, boolean withReviewReason,
			@Nullable PersonsValues persons) {
		return new Shadowed(organization.id(), promptVersion, madeAt, withReviewReason, category, priority, team,
				persons);
	}

	private static PersonsValues persons(@Nullable TicketCategory category, TicketPriority priority, String team) {
		return new PersonsValues(category, priority, team);
	}

	private Counted counted(NamedRef organization, String promptVersion, Kind kind, boolean withoutReviewReason,
			long proposals) {
		return new Counted(organization.id(), promptVersion, kind, withoutReviewReason, proposals, EARLIER);
	}

	private static TriageNumbers.Entry entry(TriageNumbers numbers, NamedRef organization) {
		return numbers.items().stream().filter(entry -> entry.organization().equals(organization)).findFirst()
				.orElseThrow();
	}

	private static TriageNumbers.Version onlyVersion(TriageNumbers numbers, NamedRef organization) {
		var versions = entry(numbers, organization).versions();
		assertThat(versions).hasSize(1);
		return versions.getFirst();
	}

	private static TriageNumbers.Version version(List<TriageNumbers.Version> versions, String promptVersion) {
		return versions.stream().filter(version -> version.promptVersion().equals(promptVersion)).findFirst()
				.orElseThrow();
	}

}
