package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.NamedRef;
import io.swagger.v3.oas.annotations.media.Schema;

/// A ticket's triage as support staff read it.
record TicketTriage(
		@Schema(requiredMode = REQUIRED, nullable = true, description = "null for a ticket raised before triage "
				+ "existed, which has none") @Nullable TriageState state,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "How a completed triage ended; null until "
				+ "it is completed") @Nullable TriageOutcome outcome,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "Why the latest analysis did not end in a "
				+ "proposal, in English; null once one did or support staff retried the triage")
		@Nullable String failureReason,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The support staff member who took the "
				+ "proposal awaiting review; null when nobody did") @Nullable NamedRef reviewer,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The latest analysis's proposal; null while it "
				+ "is kept in shadow, which hides its values, rationale and sources until a person has given the "
				+ "ticket a team and `personsValues` can be set beside it (triage ADR 0010)")
		@Nullable TriageProposal proposal,
		@Schema(requiredMode = REQUIRED, description = "Whether the latest analysis's proposal was made in shadow "
				+ "mode, which is the reason `proposal` is null while it is hidden") boolean shadowProposal,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "What a person decided, to set beside a "
				+ "shadow proposal: the ticket's category, priority and team right after a person first gave it a "
				+ "team; null for a proposal that is not a shadow one, and while no person has") @Nullable PersonsValues personsValues) {

	static final TicketTriage NONE = new TicketTriage(null, null, null, null, null, false, null);

}
