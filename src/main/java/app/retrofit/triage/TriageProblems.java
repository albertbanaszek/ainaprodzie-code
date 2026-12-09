package app.retrofit.triage;

import app.retrofit.platform.ProblemException;

/// The refusals of triage's endpoints, each with its stable slug.
final class TriageProblems {

	private TriageProblems() {
	}

	/// The body the ticket endpoints answer for a ticket the caller cannot see, so a customer cannot tell that their
	/// ticket has a triage.
	static ProblemException notFound(String reference) {
		return ProblemException.notFound("ticket/not-found", "Ticket not found",
				"There is no ticket " + reference + " you can see.");
	}

	/// What a customer is answered for the review queue and the triage modes, which to them do not exist.
	static ProblemException notFound() {
		return ProblemException.notFound("triage/not-found", "Not found", "There is no triage you can see.");
	}

	/// A mode set for an organization that does not exist.
	static ProblemException organizationNotFound() {
		return ProblemException.notFound("organization/not-found", "Organization not found",
				"The organization was not found.");
	}

	/// A decision on a proposal that no longer awaits one: another reviewer decided it, a later analysis replaced
	/// it, or the ticket has no triage.
	static ProblemException notAwaitingReview(String reference) {
		return ProblemException.conflict("triage/not-awaiting-review", "Proposal not awaiting review",
				"The proposal for ticket " + reference + " is not awaiting review.");
	}

	static ProblemException overridden(String reference) {
		return ProblemException.conflict("triage/overridden", "Proposal overridden",
				"Ticket " + reference + " was changed by a person after the analysis, so nothing was applied.");
	}

	static ProblemException needsAnalysisAgain(String reference) {
		return ProblemException.conflict("triage/needs-analysis-again", "Ticket needs analysis again",
				"The title or description of ticket " + reference + " changed after the analysis, so the ticket "
						+ "will be analysed again.");
	}

	static ProblemException notFailed(String reference) {
		return ProblemException.conflict("triage/not-failed", "Triage not failed",
				"The triage of ticket " + reference + " has not failed, so there is nothing to retry.");
	}

}
