package app.retrofit.triage;

/// How far triage reaches for an organization (triage ADR 0009). The values are in the order of the ladder, from the
/// least automation to the most, so that a later mode below one of these goes before it. The names are the ones the
/// `triage_mode_mode_check` constraint spells.
enum TriageMode {

	/// The worker analyses nothing, and a new ticket still gets its triage state, pending analysis. People decide the
	/// proposals that wait, and retry the failed triages, as in any mode.
	STOPPED,

	/// The worker analyses and stores the proposal, which applies nothing, never waits for review and is hidden from
	/// support staff until it is compared with what a person decided (triage ADR 0010).
	SHADOW,

	/// Every proposal waits for a person, a clear-cut one too, with the review reasons it has, which may be none.
	REVIEW,

	/// A proposal without a review reason is applied, one with a review reason waits.
	AUTOMATIC

}
