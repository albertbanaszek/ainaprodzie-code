package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.AuditedField;
import app.retrofit.ticket.TicketAuditEntry;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.ticket.TicketSummary;
import io.swagger.v3.oas.annotations.media.Schema;

/// What a person decided for a ticket: the category, priority and team it had right after a person first gave it a
/// team, the point a shadow proposal is compared at (triage ADR 0010).
///
/// A shadow proposal always proposes all three values, so a person's value equals the proposed one when both are the
/// same category, the same priority or the same team name; a category left empty equals none.
record PersonsValues(
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The category the person left or chose; "
				+ "null for a ticket whose category nobody set, which no proposed category equals")
		@Nullable TicketCategory category,
		@Schema(requiredMode = REQUIRED, description = "The priority the person left or chose")
		TicketPriority priority,
		@Schema(requiredMode = REQUIRED, description = "The name of the team the person gave the ticket, as the "
				+ "audit history spells it; team names are unique", example = "Billing") String team) {

	/// The person's values for a ticket, or empty while no person has given it a team. A person is anyone but the
	/// triage account `triageAccount`; an assignment the chat makes for a support staff member is the member's
	/// (chat ADR 0011).
	///
	/// The audit history records changes as text and not the ticket's first values, so the values are the ticket's
	/// `present` ones with the changes after the point taken back: the first change after it of a field holds, as its
	/// old value, what the field had at the point. The entries of one change share one instant, so the change that
	/// gave the team is the point and every entry of it stays.
	///
	/// A function of its three inputs, apart from where they are read, so a number over many tickets can call it once
	/// for each.
	static Optional<PersonsValues> of(TicketSummary present, List<TicketAuditEntry> history, UUID triageAccount) {
		var given = history.stream()
				.filter(entry -> entry.field() == AuditedField.TEAM && entry.newValue() != null
						&& !entry.actor().id().equals(triageAccount))
				.findFirst();
		if (given.isEmpty()) {
			return Optional.empty();
		}
		var point = given.get().changedAt();
		var category = present.category();
		var priority = present.priority();
		var categoryTakenBack = false;
		var priorityTakenBack = false;
		for (var entry : history) {
			if (!entry.changedAt().isAfter(point)) {
				continue;
			}
			if (entry.field() == AuditedField.CATEGORY && !categoryTakenBack) {
				category = entry.oldValue() == null ? null : TicketCategory.valueOf(entry.oldValue());
				categoryTakenBack = true;
			}
			else if (entry.field() == AuditedField.PRIORITY && !priorityTakenBack) {
				priority = TicketPriority.valueOf(entry.oldValue());
				priorityTakenBack = true;
			}
		}
		return Optional.of(new PersonsValues(category, priority, given.get().newValue()));
	}

}
