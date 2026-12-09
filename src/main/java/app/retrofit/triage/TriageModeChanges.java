package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.time.Instant;
import java.util.List;

import org.jspecify.annotations.Nullable;

import app.retrofit.ticket.NamedRef;
import io.swagger.v3.oas.annotations.media.Schema;

/// One page of the history of triage mode changes, the latest first: the changes of an organization's mode and the
/// changes of the ceiling.
record TriageModeChanges(@Schema(requiredMode = REQUIRED) List<Change> items,
		@Schema(requiredMode = REQUIRED, description = "Changes on all pages together") long total) {

	/// One change of one organization's mode, or of the ceiling: who made it, when, and the mode that applied before
	/// and after.
	@Schema(name = "TriageModeChange")
	record Change(@Schema(requiredMode = REQUIRED, nullable = true, description = "The organization whose mode "
			+ "changed, none for a change of the ceiling") @Nullable NamedRef organization,
			@Schema(requiredMode = REQUIRED) NamedRef changedBy, @Schema(requiredMode = REQUIRED) Instant changedAt,
			@Schema(requiredMode = REQUIRED, description = "The mode the organization was in before, which for its "
					+ "first change is the one an organization without a stored mode is in") TriageMode before,
			@Schema(requiredMode = REQUIRED) TriageMode after) {
	}

}
