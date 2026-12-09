package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.time.Instant;
import java.util.Comparator;
import java.util.EnumSet;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.UUID;
import java.util.function.BinaryOperator;
import java.util.function.Predicate;
import java.util.stream.Collectors;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import io.swagger.v3.oas.annotations.media.Schema;

/// How the proposals of each organization are doing, per prompt version, beside the control that moves its triage mode
/// (triage ADR 0009). Each proposal counts under the mode it was made in, never under the one its organization has
/// today. The app shows these numbers and enforces no threshold: a person moves the mode.
///
/// A group of numbers belongs to a mode, and a [Version] holds one group per mode that has numbers to show. The
/// shadow group is the agreement of the shadow proposals with what a person decided (triage ADR 0010).
record TriageNumbers(@Schema(requiredMode = REQUIRED, description = "Every organization, by name") List<Entry> items) {

	/// One organization's numbers.
	@Schema(name = "OrganizationTriageNumbers")
	record Entry(@Schema(requiredMode = REQUIRED) NamedRef organization,
			@Schema(requiredMode = REQUIRED, description = "One entry per prompt version of a proposal that was "
					+ "decided or applied, or kept in shadow, the version of the newest proposal first; empty for an "
					+ "organization with none") List<Version> versions) {
	}

	/// The numbers of one organization's proposals that one prompt version made.
	@Schema(name = "PromptVersionNumbers")
	record Version(@Schema(requiredMode = REQUIRED) String promptVersion, @Schema(requiredMode = REQUIRED) Review review,
			@Schema(requiredMode = REQUIRED) Automatic automatic, @Schema(requiredMode = REQUIRED) Shadow shadow) {
	}

	/// The proposals made in review mode that a person decided. A proposal still waiting is in no number.
	@Schema(name = "ReviewNumbers")
	record Review(@Schema(requiredMode = REQUIRED, description = "Approved, which includes a correction that "
			+ "changed none of the three values (triage ADR 0005)") long approved,
			@Schema(requiredMode = REQUIRED) long corrected, @Schema(requiredMode = REQUIRED) long dismissed,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "corrected / (approved + corrected), from "
					+ "0 to 1; null when none was approved or corrected, a dismissal being in neither term")
			@Nullable Double correctionShare,
			@Schema(requiredMode = REQUIRED, description = "Of the decided proposals, how many had no review reason")
			long decidedWithoutReviewReason,
			@Schema(requiredMode = REQUIRED, description = "Of those without a review reason, how many a reviewer "
					+ "approved unchanged") long approvedWithoutReviewReason) {
	}

	/// The clear-cut proposals made in automatic mode: how many were applied and how many a person overrode, by
	/// changing the ticket's category, priority or team, or resolving or closing it, before they were.
	@Schema(name = "AutomaticNumbers")
	record Automatic(@Schema(requiredMode = REQUIRED) long applied, @Schema(requiredMode = REQUIRED) long overridden) {
	}

	/// The shadow proposals, compared with what a person decided (triage ADR 0010). The shares are over the compared
	/// proposals only: one whose ticket no person has given a team is not compared yet, which is no miss.
	@Schema(name = "ShadowNumbers")
	record Shadow(@Schema(requiredMode = REQUIRED) long proposals,
			@Schema(requiredMode = REQUIRED, description = "Of the proposals, those whose ticket a person has given a "
					+ "team, which is the point they are compared at") long compared,
			@Schema(requiredMode = REQUIRED, description = "Of the proposals, those whose ticket no person has given a "
					+ "team yet; a count of its own, never a miss") long notComparedYet,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "Of the compared proposals, the share with "
					+ "a category equal to the person's, from 0 to 1; a category the person left empty equals none. "
					+ "Null when none is compared") @Nullable Double categoryAgreement,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "Of the compared proposals, the share with "
					+ "a priority equal to the person's, from 0 to 1; null when none is compared")
			@Nullable Double priorityAgreement,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "Of the compared proposals, the share with "
					+ "a team equal to the person's, by name, from 0 to 1; null when none is compared")
			@Nullable Double teamAgreement,
			@Schema(requiredMode = REQUIRED, description = "Of the compared proposals, those whose priority is exactly "
					+ "one step from the person's on the ladder of low, normal, high and critical; an equal priority "
					+ "is not one") long priorityOffByOneStep,
			@Schema(requiredMode = REQUIRED, description = "Of the proposals, how many had a review reason") long
					withReviewReason) {
	}

	/// What a proposal counts as, which its mode and the way it ended decide.
	enum Kind {

		/// Made in review mode and decided: approved, which includes a correction that changed nothing.
		APPROVED,

		/// Made in review mode and decided: corrected.
		CORRECTED,

		/// Made in review mode and decided: dismissed.
		DISMISSED,

		/// Made in automatic mode without a review reason, and applied.
		APPLIED_AUTOMATICALLY,

		/// Made in automatic mode without a review reason, and overridden.
		OVERRIDDEN;

		private static final EnumSet<Kind> DECIDED = EnumSet.of(APPROVED, CORRECTED, DISMISSED);

	}

	/// `proposals` of one organization and prompt version that count as `kind`, the newest of them made at `latest`.
	record Counted(UUID organizationId, String promptVersion, Kind kind, boolean withoutReviewReason, long proposals,
			Instant latest) {
	}

	/// One shadow proposal of one organization and prompt version, made at `madeAt`, with the values it proposes and the
	/// `persons` values of its ticket; `null` while no person has given the ticket a team, which is not a miss.
	record Shadowed(UUID organizationId, String promptVersion, Instant madeAt, boolean withReviewReason,
			TicketCategory category, TicketPriority priority, String team, @Nullable PersonsValues persons) {

		/// Where the proposal and the person's values agree; `null` when the proposal is not compared yet.
		@Nullable Comparison comparison() {
			if (persons == null) {
				return null;
			}
			return new Comparison(category == persons.category(), priority == persons.priority(),
					team.equals(persons.team()), Math.abs(priority.ordinal() - persons.priority().ordinal()) == 1);
		}

	}

	/// Whether the proposed category, priority and team equal the person's, and whether the priority is exactly one
	/// step from it on the ladder, in the order the code gives the priorities.
	record Comparison(boolean sameCategory, boolean samePriority, boolean sameTeam, boolean priorityOffByOneStep) {
	}

	/// The numbers of every organization in `organizations`, in their order, from the counted proposals and the shadow
	/// ones.
	static TriageNumbers of(List<NamedRef> organizations, List<Counted> counted, List<Shadowed> shadowed) {
		var countedByOrganization = counted.stream().collect(Collectors.groupingBy(Counted::organizationId));
		var shadowedByOrganization = shadowed.stream().collect(Collectors.groupingBy(Shadowed::organizationId));
		return new TriageNumbers(organizations.stream()
				.map(organization -> new Entry(organization,
						versions(countedByOrganization.getOrDefault(organization.id(), List.of()),
								shadowedByOrganization.getOrDefault(organization.id(), List.of()))))
				.toList());
	}

	/// `agreed / compared`; `null`, not 0, when nothing is compared: a share of no comparison would read as a result.
	static @Nullable Double agreement(long agreed, long compared) {
		return compared == 0 ? null : (double) agreed / compared;
	}

	/// `corrected / (approved + corrected)`; `null`, not 0, when there is nothing to divide: a share of no decision
	/// would read as a result.
	static @Nullable Double correctionShare(long approved, long corrected) {
		var decided = approved + corrected;
		return decided == 0 ? null : (double) corrected / decided;
	}

	/// One organization's counts split by prompt version, the version of the newest proposal first.
	private static List<Version> versions(List<Counted> counted, List<Shadowed> shadowed) {
		Map<String, List<Counted>> countedByVersion = counted.stream()
				.collect(Collectors.groupingBy(Counted::promptVersion));
		Map<String, List<Shadowed>> shadowedByVersion = shadowed.stream()
				.collect(Collectors.groupingBy(Shadowed::promptVersion));
		BinaryOperator<Instant> later = BinaryOperator.maxBy(Comparator.naturalOrder());
		Map<String, Instant> newest = new HashMap<>();
		counted.forEach(entry -> newest.merge(entry.promptVersion(), entry.latest(), later));
		shadowed.forEach(entry -> newest.merge(entry.promptVersion(), entry.madeAt(), later));
		return newest.entrySet().stream()
				.sorted(Map.Entry.<String, Instant>comparingByValue().reversed()
						.thenComparing(Map.Entry.comparingByKey()))
				.map(entry -> version(entry.getKey(), countedByVersion.getOrDefault(entry.getKey(), List.of()),
						shadowedByVersion.getOrDefault(entry.getKey(), List.of())))
				.toList();
	}

	private static Version version(String promptVersion, List<Counted> counted, List<Shadowed> shadowed) {
		var approved = sum(counted, kind -> kind == Kind.APPROVED, false);
		var corrected = sum(counted, kind -> kind == Kind.CORRECTED, false);
		return new Version(promptVersion,
				new Review(approved, corrected, sum(counted, kind -> kind == Kind.DISMISSED, false),
						correctionShare(approved, corrected), sum(counted, Kind.DECIDED::contains, true),
						sum(counted, kind -> kind == Kind.APPROVED, true)),
				new Automatic(sum(counted, kind -> kind == Kind.APPLIED_AUTOMATICALLY, false),
						sum(counted, kind -> kind == Kind.OVERRIDDEN, false)),
				shadow(shadowed));
	}

	private static Shadow shadow(List<Shadowed> shadowed) {
		var comparisons = shadowed.stream().map(Shadowed::comparison).filter(Objects::nonNull).toList();
		var compared = comparisons.size();
		return new Shadow(shadowed.size(), compared, shadowed.size() - compared,
				agreement(comparisons.stream().filter(Comparison::sameCategory).count(), compared),
				agreement(comparisons.stream().filter(Comparison::samePriority).count(), compared),
				agreement(comparisons.stream().filter(Comparison::sameTeam).count(), compared),
				comparisons.stream().filter(Comparison::priorityOffByOneStep).count(),
				shadowed.stream().filter(Shadowed::withReviewReason).count());
	}

	/// The proposals counted as a kind `of` interest, only those without a review reason when `withoutReviewReason`.
	private static long sum(List<Counted> counted, Predicate<Kind> of, boolean withoutReviewReason) {
		return counted.stream()
				.filter(entry -> of.test(entry.kind()) && (!withoutReviewReason || entry.withoutReviewReason()))
				.mapToLong(Counted::proposals)
				.sum();
	}

}
