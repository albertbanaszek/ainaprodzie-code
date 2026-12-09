package app.retrofit.triage;

/// Where a ticket's triage stands, apart from the ticket's status. The names are the ones the
/// `triage_state_state_check` constraint spells.
enum TriageState {

	PENDING_ANALYSIS, ANALYZING, AWAITING_REVIEW, COMPLETED, FAILED

}
