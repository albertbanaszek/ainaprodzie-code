package app.retrofit.triage;

import java.time.Clock;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Objects;
import java.util.UUID;
import java.util.function.Function;

import org.jspecify.annotations.Nullable;
import org.springframework.context.ApplicationEventPublisher;
import org.springframework.stereotype.Service;
import org.springframework.transaction.support.TransactionTemplate;

import app.retrofit.organization.Caller;
import app.retrofit.organization.CallerLookup;
import app.retrofit.organization.OrganizationAccess;
import app.retrofit.platform.FieldError;
import app.retrofit.platform.ProblemException;
import app.retrofit.platform.Validations;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.ticket.TicketQueries;
import app.retrofit.triage.TriageStates.Applied;

/// The review of a triage proposal (triage ADR 0005): support staff take it, then approve it, correct it or dismiss
/// it, and retry a failed triage. Any support staff member may, whoever took the proposal; to a customer a triage
/// does not exist. Every command answers the triage as it then stands.
///
/// A decision names the proposal the reviewer read, so one made for an earlier analysis is refused rather than
/// applied to a proposal nobody looked at. Repeating a decision that already stands answers the triage as it is
/// (ADR 0003).
@Service
class TriageReview {

	private static final int DISMISSAL_REASON_MAX = 500;

	private static final List<String> CATEGORIES = Arrays.stream(TicketCategory.values()).map(Enum::name).toList();

	private static final List<String> PRIORITIES = Arrays.stream(TicketPriority.values()).map(Enum::name).toList();

	private final CallerLookup callers;

	private final TicketQueries tickets;

	private final OrganizationAccess organizations;

	private final TriageStates states;

	private final ProposalApplication application;

	private final TransactionTemplate transaction;

	private final Clock clock;

	private final ApplicationEventPublisher events;

	TriageReview(CallerLookup callers, TicketQueries tickets, OrganizationAccess organizations, TriageStates states,
			ProposalApplication application, TransactionTemplate transaction, Clock clock,
			ApplicationEventPublisher events) {
		this.callers = callers;
		this.tickets = tickets;
		this.organizations = organizations;
		this.states = states;
		this.application = application;
		this.transaction = transaction;
		this.clock = clock;
		this.events = events;
	}

	/// Records the caller as the reviewer of the proposal awaiting review, for everyone to see. It blocks nobody:
	/// another reviewer may take it over or decide it.
	TicketTriage take(UUID callerId, String reference) {
		var reviewer = reviewer(callerId, reference);
		return transaction.execute(_ -> {
			var ticketId = lock(reviewer, reference, TriageProblems::notAwaitingReview);
			var triage = states.find(reference).orElseThrow();
			if (triage.state() != TriageState.AWAITING_REVIEW) {
				throw TriageProblems.notAwaitingReview(reference);
			}
			if (triage.reviewer() == null || !triage.reviewer().id().equals(reviewer.id())) {
				states.take(ticketId, reviewer.id(), clock.instant());
			}
			return states.find(reference).orElseThrow();
		});
	}

	/// Applies the proposal's values to the ticket as the caller.
	TicketTriage approve(UUID callerId, String reference, @Nullable UUID proposalId) {
		return correct(callerId, reference, proposalId, null, null, null);
	}

	/// Applies the proposal's values to the ticket as the caller, with each of `category`, `priority` and `teamId`
	/// that is given in place of the proposed one. A correction that changes none of them is an approval.
	TicketTriage correct(UUID callerId, String reference, @Nullable UUID proposalId, @Nullable String category,
			@Nullable String priority, @Nullable UUID teamId) {
		var reviewer = reviewer(callerId, reference);
		var errors = new ArrayList<FieldError>();
		requireProposal(errors, proposalId);
		var knownCategory = category == null ? null
				: Validations.requireAllowed(errors, "category", category, CATEGORIES);
		var knownPriority = priority == null ? null
				: Validations.requireAllowed(errors, "priority", priority, PRIORITIES);
		if (teamId != null
				&& organizations.teamsVisibleTo(reviewer).stream().noneMatch(team -> team.id().equals(teamId))) {
			errors.add(new FieldError("teamId", "teamId.unknown", "No such team."));
		}
		Validations.throwIfInvalid(errors);

		var result = transaction.execute(_ -> {
			var read = read(reviewer, reference, proposalId);
			var proposal = read.proposal();
			var values = new Applied(
					knownCategory == null ? proposal.category() : TicketCategory.valueOf(knownCategory),
					knownPriority == null ? proposal.priority() : TicketPriority.valueOf(knownPriority),
					teamId == null ? proposal.team().id() : teamId);
			if (!read.awaitingReview()) {
				var decision = proposal.decision();
				if (decision != null && decision.team() != null && decision.category() == values.category()
						&& decision.priority() == values.priority() && decision.team().id().equals(values.teamId())) {
					return ProposalApplication.Result.APPLIED;
				}
				throw TriageProblems.notAwaitingReview(reference);
			}
			var now = clock.instant();
			var applied = application.apply(reviewer, read.ticketId(), reference, states.analyzed(proposal.id()),
					values, now);
			if (applied == ProposalApplication.Result.APPLIED) {
				var unchanged = values.equals(
						new Applied(proposal.category(), proposal.priority(), proposal.team().id()));
				decide(read, reference, unchanged ? TriageOutcome.APPROVED : TriageOutcome.CORRECTED, reviewer, values,
						null, now);
			}
			return applied;
		});
		// The invalidation is committed by now: the refusal says what became of the proposal.
		return switch (result) {
			case APPLIED -> states.find(reference).orElseThrow();
			case OVERRIDDEN -> throw TriageProblems.overridden(reference);
			case TEXT_CHANGED -> throw TriageProblems.needsAnalysisAgain(reference);
		};
	}

	/// Completes the triage without changing the ticket, and records why.
	TicketTriage dismiss(UUID callerId, String reference, @Nullable UUID proposalId, @Nullable String reason) {
		var reviewer = reviewer(callerId, reference);
		var errors = new ArrayList<FieldError>();
		requireProposal(errors, proposalId);
		var stored = reason == null ? "" : reason.strip();
		if (stored.isEmpty()) {
			errors.add(new FieldError("reason", "field.required", "Must not be blank."));
		}
		if (stored.codePointCount(0, stored.length()) > DISMISSAL_REASON_MAX) {
			errors.add(new FieldError("reason", "field.too-long",
					"Must be at most " + DISMISSAL_REASON_MAX + " characters."));
		}
		if (stored.indexOf('\u0000') >= 0) {
			errors.add(new FieldError("reason", "field.invalid", "Must not contain the NUL character."));
		}
		Validations.throwIfInvalid(errors);

		return transaction.execute(_ -> {
			var read = read(reviewer, reference, proposalId);
			if (!read.awaitingReview()) {
				var decision = read.proposal().decision();
				if (decision != null && stored.equals(decision.dismissalReason())) {
					return read.triage();
				}
				throw TriageProblems.notAwaitingReview(reference);
			}
			return decide(read, reference, TriageOutcome.DISMISSED, reviewer, null, stored, clock.instant());
		});
	}

	/// Completes the triage with the reviewer's decision, and publishes it for what follows a decision once it is
	/// committed (triage ADR 0007).
	private TicketTriage decide(Read read, String reference, TriageOutcome outcome, Caller.Support reviewer,
			@Nullable Applied applied, @Nullable String dismissalReason, Instant now) {
		var takenAt = states.takenAt(read.ticketId(), reviewer.id());
		states.decide(read.ticketId(), read.proposal().id(), outcome, reviewer.id(), applied, dismissalReason, now);
		var triage = states.find(reference).orElseThrow();
		var proposal = Objects.requireNonNull(triage.proposal());
		events.publishEvent(
				new ReviewDecided(proposal, Objects.requireNonNull(proposal.decision()), outcome, takenAt));
		return triage;
	}

	/// Returns a failed triage to pending analysis with every attempt ahead of it.
	TicketTriage retry(UUID callerId, String reference) {
		var reviewer = reviewer(callerId, reference);
		return transaction.execute(_ -> {
			var ticketId = lock(reviewer, reference, TriageProblems::notFailed);
			if (states.find(reference).orElseThrow().state() != TriageState.FAILED) {
				throw TriageProblems.notFailed(reference);
			}
			states.analyzeAgain(ticketId, clock.instant());
			return states.find(reference).orElseThrow();
		});
	}

	/// The caller as support staff. To a customer the triage of their own ticket does not exist.
	private Caller.Support reviewer(UUID callerId, String reference) {
		if (!(callers.current(callerId) instanceof Caller.Support support)) {
			throw TriageProblems.notFound(reference);
		}
		return support;
	}

	/// Locks the ticket's triage state for the transaction and answers the ticket's id. A ticket raised before
	/// triage existed has no triage, so nothing of it awaits review or has failed: it is refused as `withoutTriage`.
	private UUID lock(Caller.Support reviewer, String reference, Function<String, ProblemException> withoutTriage) {
		return states.lock(reference).orElseThrow(() -> tickets.find(reviewer, reference).isPresent()
				? withoutTriage.apply(reference) : TriageProblems.notFound(reference));
	}

	/// The triage a decision is about, read under the lock on its state, with the proposal the decision names. A
	/// proposal that is not the ticket's latest is refused: a later analysis replaced what the reviewer read.
	private Read read(Caller.Support reviewer, String reference, @Nullable UUID proposalId) {
		var ticketId = lock(reviewer, reference, TriageProblems::notAwaitingReview);
		var triage = states.find(reference).orElseThrow();
		var proposal = triage.proposal();
		if (proposal == null || !proposal.id().equals(proposalId)) {
			throw TriageProblems.notAwaitingReview(reference);
		}
		return new Read(ticketId, triage, proposal);
	}

	private record Read(UUID ticketId, TicketTriage triage, TriageProposal proposal) {

		boolean awaitingReview() {
			return triage.state() == TriageState.AWAITING_REVIEW;
		}

	}

	private static void requireProposal(List<FieldError> errors, @Nullable UUID proposalId) {
		if (proposalId == null) {
			errors.add(new FieldError("proposalId", "field.required", "Must not be null."));
		}
	}

}
