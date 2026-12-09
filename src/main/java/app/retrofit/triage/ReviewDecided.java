package app.retrofit.triage;

import java.time.Instant;

import org.jspecify.annotations.Nullable;

/// A reviewer's decision completed a triage: the `proposal`, the `decision` as it is stored on it, the `outcome` the
/// triage is completed with, which is approved, corrected or dismissed, and when the reviewer who decided took the
/// proposal, `null` when they decided without taking it. [TriageReview] publishes it inside the decision's
/// transaction, only for a decision that changed the triage's state.
record ReviewDecided(TriageProposal proposal, TriageProposal.Decision decision, TriageOutcome outcome,
		@Nullable Instant takenAt) {
}
