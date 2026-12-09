package app.retrofit.triage;

import java.time.Instant;
import java.util.Objects;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Propagation;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.organization.Caller;
import app.retrofit.ticket.EntityTags;
import app.retrofit.ticket.TicketChanges;
import app.retrofit.ticket.TicketChanges.Field;
import app.retrofit.ticket.TicketCommands;
import app.retrofit.ticket.TicketDetails;
import app.retrofit.ticket.TicketQueries;
import app.retrofit.ticket.TicketStatus;
import app.retrofit.triage.TriageStates.Analyzed;
import app.retrofit.triage.TriageStates.Applied;
import app.retrofit.triage.TriageStates.Claim;
import app.retrofit.triage.TriageStates.NewProposal;

/// Stores an analysis's proposal and applies a proposal's values to its ticket, automatically when the proposal is
/// clear-cut and for a reviewer otherwise, unless the ticket has changed in a way that invalidates the proposal
/// (triage ADR 0005), in which case it settles the triage instead. The check compares fields, not versions: a
/// comment or a new assignee raises the ticket's version and decides nothing the proposal is about.
///
/// The ticket's row is locked from the check to the end of the caller's transaction, so no change lands between the
/// two. A ticket a person has decided on is overridden even when its text changed too: a new analysis would propose
/// over that person's values.
@Service
class ProposalApplication {

	enum Result {

		/// The ticket holds the values now.
		APPLIED,

		/// A person changed the ticket's category, priority or team, or resolved or closed it, since the analysis.
		/// Nothing was applied, and the triage is completed as overridden.
		OVERRIDDEN,

		/// The ticket's title or description changed since the analysis, so the proposal was made for another text.
		/// Nothing was applied, and the triage is pending analysis again.
		TEXT_CHANGED

	}

	private final TicketQueries tickets;

	private final TicketCommands commands;

	private final TriageStates states;

	private final TriageModes modes;

	ProposalApplication(TicketQueries tickets, TicketCommands commands, TriageStates states, TriageModes modes) {
		this.tickets = tickets;
		this.commands = commands;
		this.states = states;
		this.modes = modes;
	}

	/// Writes the `values` a `reviewer` decided on to the ticket `reference`, in one merge patch (ADR 0002), when the
	/// ticket still holds what the proposal was `analyzed` against.
	///
	/// [Result#APPLIED] leaves the triage to the caller, who records the reviewer's decision. The other two results
	/// settle the triage of `ticketId` here.
	@Transactional(propagation = Propagation.MANDATORY)
	Result apply(Caller.Support reviewer, UUID ticketId, String reference, Analyzed analyzed, Applied values,
			Instant now) {
		var ticket = locked(reviewer, reference);
		var invalidated = invalidated(ticket, ticketId, analyzed, now);
		if (invalidated != null) {
			return invalidated;
		}
		write(reviewer, ticket, values);
		return Result.APPLIED;
	}

	/// Stores the `proposal` of the analysis that ran under `claim` and, when it is clear-cut and the ticket's
	/// organization is in automatic mode, writes its values to the ticket as the triage `account` and completes the
	/// triage as applied automatically. It answers `false`, with nothing written, when the claim's lease ran out.
	///
	/// The proposal records the mode that applies to the ticket's organization now (triage ADR 0009), read here with
	/// the ticket's row locked, not the one the claim saw: in review mode a proposal waits whatever its review reasons,
	/// which may be none, and is checked against the ticket when a person decides it. In shadow mode it is stored with
	/// its review reasons and the triage is completed as shadow: nothing is applied, nothing waits, and the ticket is
	/// not checked, because nothing is written to it. While the mode is stopped the analysis is discarded: nothing is
	/// stored and the triage returns to pending analysis with the attempts it had.
	///
	/// Whether the proposal is clear-cut is decided here, once, with the ticket's row locked. The analysis names the
	/// review reasons its answer and its search show. The one that depends on the ticket's assignee is read from the
	/// ticket as it is now, because a person may have taken or left the ticket during the analysis: a proposal that
	/// would remove the assignee awaits review with that reason.
	///
	/// A proposal that would otherwise be applied and that the ticket has invalidated meanwhile is settled as
	/// [#apply] settles it, and stored as history. Proposal and application are one transaction, so a ticket never
	/// holds values whose proposal was not stored.
	@Transactional(propagation = Propagation.MANDATORY)
	boolean propose(Caller.Support account, Claim claim, NewProposal proposal, @Nullable String traceId, Instant now) {
		if (!states.awaitReview(claim, now)) {
			return false;
		}
		var ticketId = claim.ticketId();
		var ticket = locked(account, claim.reference());
		var mode = modes.applying(ticket.summary().organization().id());
		if (mode == TriageMode.STOPPED) {
			states.discard(ticketId, now);
			return true;
		}
		var automatic = mode == TriageMode.AUTOMATIC;
		if (automatic && proposal.reviewReasons().isEmpty()
				&& invalidated(ticket, ticketId, proposal.analyzed(), now) != null) {
			states.store(ticketId, proposal, mode, traceId, now);
			return true;
		}
		var stored = ReviewReason.assignedInOtherTeam(ticket.summary(), proposal.teamId())
				? proposal.heldFor(ReviewReason.ASSIGNED_IN_OTHER_TEAM) : proposal;
		states.store(ticketId, stored, mode, traceId, now);
		if (mode == TriageMode.SHADOW) {
			states.complete(ticketId, TriageOutcome.SHADOW, now);
		}
		else if (automatic && stored.reviewReasons().isEmpty()) {
			write(account, ticket, new Applied(proposal.category(), proposal.priority(), proposal.teamId()));
			states.complete(ticketId, TriageOutcome.APPLIED_AUTOMATICALLY, now);
		}
		return true;
	}

	/// Settles the triage of the `claim` without an analysis when the ticket's latest proposal was made for the text it
	/// holds now, and says so. The triage becomes what that proposal's own fate makes it: completed as shadow for a
	/// shadow proposal, completed with the outcome of the person's decision for a decided one, completed as applied
	/// automatically for an automatic one without a review reason whose values the ticket holds, and otherwise awaiting
	/// review with it. Nothing already settled returns to the review queue. It writes nothing when the claim's lease
	/// ran out.
	///
	/// The text is read with the ticket's row locked, so it is the one the proposal is compared with.
	@Transactional(propagation = Propagation.MANDATORY)
	boolean settleProposed(Caller.Support account, Claim claim, Instant now) {
		var ticket = locked(account, claim.reference());
		var stored = states.latestProposalFor(claim.ticketId(), ticket.summary().title(), ticket.description());
		if (stored.isEmpty()) {
			return false;
		}
		var proposal = stored.get();
		var outcome = proposal.mode() == TriageMode.SHADOW ? TriageOutcome.SHADOW
				: proposal.decision() != null ? proposal.decision()
				: proposal.mode() == TriageMode.AUTOMATIC && proposal.clearCut() && holds(ticket, proposal.values())
						? TriageOutcome.APPLIED_AUTOMATICALLY : null;
		if (states.awaitReview(claim, now) && outcome != null) {
			states.complete(claim.ticketId(), outcome, now);
		}
		return true;
	}

	private static boolean holds(TicketDetails ticket, Applied values) {
		var summary = ticket.summary();
		return summary.category() == values.category() && summary.priority() == values.priority()
				&& Objects.equals(summary.team() == null ? null : summary.team().id(), values.teamId());
	}

	private TicketDetails locked(Caller.Support author, String reference) {
		return tickets.findLocked(author, reference)
				.orElseThrow(() -> new IllegalStateException("Ticket " + reference + " has a triage and no ticket"));
	}

	/// Settles the triage of a ticket that no longer holds what its proposal was `analyzed` against, and says how;
	/// `null` when the proposal is still valid.
	private @Nullable Result invalidated(TicketDetails ticket, UUID ticketId, Analyzed analyzed, Instant now) {
		var summary = ticket.summary();
		if (summary.category() != analyzed.category() || summary.priority() != analyzed.priority()
				|| !Objects.equals(summary.team() == null ? null : summary.team().id(), analyzed.teamId())
				|| summary.status() == TicketStatus.RESOLVED || summary.status() == TicketStatus.CLOSED) {
			states.complete(ticketId, TriageOutcome.OVERRIDDEN, now);
			return Result.OVERRIDDEN;
		}
		if (!summary.title().equals(analyzed.title()) || !ticket.description().equals(analyzed.description())) {
			states.analyzeAgain(ticketId, now);
			return Result.TEXT_CHANGED;
		}
		return null;
	}

	private void write(Caller.Support author, TicketDetails ticket, Applied values) {
		commands.update(author.id(), ticket.summary().reference(),
				new TicketChanges(new Field.Absent<>(), new Field.Present<>(values.priority().name()),
						new Field.Present<>(values.category().name()), new Field.Present<>(values.teamId()),
						new Field.Absent<>(), new Field.Absent<>()),
				EntityTags.format(ticket.version()));
	}

}
