package app.retrofit.triage;

import java.util.List;
import java.util.UUID;

import app.retrofit.ticket.TicketSummary;

/// Why a triage proposal waits for a person (triage ADR 0005): a doubt the model raised about the ticket, a critical
/// priority, no close match in the knowledge base, or an assignee the proposed team would remove. The names are the
/// ones the `triage_proposal_review_reasons_check` constraint spells.
enum ReviewReason {

	INCOMPLETE_DESCRIPTION, AMBIGUOUS_CATEGORY, SEVERAL_TEAMS_FIT, SUSPECTED_INJECTION, CRITICAL_PRIORITY, NO_CLOSE_MATCH,
	ASSIGNED_IN_OTHER_TEAM;

	/// The doubts the model may name in its answer (triage ADR 0004); triage itself adds the others.
	static final List<ReviewReason> DOUBTS = List.of(INCOMPLETE_DESCRIPTION, AMBIGUOUS_CATEGORY, SEVERAL_TEAMS_FIT,
			SUSPECTED_INJECTION);

	/// Whether the ticket has an assignee whom a move to the proposed team would remove: an assignee is a member of
	/// the ticket's team, so a ticket that changes its team loses them.
	static boolean assignedInOtherTeam(TicketSummary ticket, UUID proposedTeamId) {
		return ticket.assignee() != null && (ticket.team() == null || !ticket.team().id().equals(proposedTeamId));
	}

}
