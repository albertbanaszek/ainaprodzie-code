package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import io.swagger.v3.oas.annotations.media.Schema;

/// How much of triage waits for support staff.
record TriageCounts(@Schema(requiredMode = REQUIRED, description = "Proposals awaiting review") long awaitingReview,
		@Schema(requiredMode = REQUIRED, description = "Failed triages, which wait for a retry") long failed) {
}
