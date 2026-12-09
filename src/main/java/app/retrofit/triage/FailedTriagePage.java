package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.time.Instant;
import java.util.List;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.TicketSummary;
import io.swagger.v3.oas.annotations.media.Schema;

/// One page of the failed triages, the one that failed last first.
record FailedTriagePage(@Schema(requiredMode = REQUIRED) List<Entry> items,
		@Schema(requiredMode = REQUIRED, description = "Failed triages on all pages together") long total) {

	/// A failed triage beside its ticket as it is now.
	@Schema(name = "FailedTriage")
	record Entry(@Schema(requiredMode = REQUIRED) TicketSummary ticket,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "Why the last analysis did not end in "
					+ "a proposal, in English") @Nullable String failureReason,
			@Schema(requiredMode = REQUIRED) Instant failedAt) {
	}

}
