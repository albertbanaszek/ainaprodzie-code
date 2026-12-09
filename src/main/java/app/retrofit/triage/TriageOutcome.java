package app.retrofit.triage;

/// How a completed triage ended (triage ADR 0005 and 0009): its proposal applied without a person, approved or
/// corrected by a reviewer and applied, dismissed, overridden by a person who changed the ticket first, or kept in
/// shadow, which applies nothing and waits for nobody. The names are the ones the `triage_state_outcome_check`
/// constraint spells.
enum TriageOutcome {

	APPLIED_AUTOMATICALLY, APPROVED, CORRECTED, DISMISSED, OVERRIDDEN, SHADOW

}
