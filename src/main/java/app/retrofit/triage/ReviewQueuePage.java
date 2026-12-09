package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.util.List;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketSummary;
import io.swagger.v3.oas.annotations.media.Schema;

/// One page of the review queue: the proposals awaiting review, the one that has waited longest first.
record ReviewQueuePage(@Schema(requiredMode = REQUIRED) List<Entry> items,
		@Schema(requiredMode = REQUIRED, description = "Proposals on all pages together") long total) {

	/// A proposal awaiting review beside its ticket as it is now. The time awaiting review runs from the proposal's
	/// `createdAt`.
	@Schema(name = "ReviewQueueEntry")
	record Entry(@Schema(requiredMode = REQUIRED) TicketSummary ticket,
			@Schema(requiredMode = REQUIRED) TriageProposal proposal,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "The support staff member who took the "
					+ "proposal; null when nobody did") @Nullable NamedRef reviewer) {
	}

}
