package app.retrofit.triage;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.function.Function;
import java.util.stream.Collectors;

import org.jspecify.annotations.Nullable;
import org.springframework.stereotype.Service;

import app.retrofit.organization.Caller;
import app.retrofit.organization.CallerLookup;
import app.retrofit.organization.OrganizationAccess;
import app.retrofit.platform.FieldError;
import app.retrofit.platform.Validations;
import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketQueries;
import app.retrofit.ticket.TicketSummary;
import app.retrofit.triage.TriageConfiguration.TriageProperties;
import app.retrofit.triage.TriageStates.Awaiting;
import app.retrofit.triage.TriageStates.Failed;

/// The read side of triage, and the one place that says who reads it: support staff only. To a customer the triage
/// of their own ticket does not exist, like an internal note.
///
/// [TriageMetrics] reads the triage states past it: a gauge has no caller to check, and it gives numbers, never a
/// ticket (triage ADR 0008).
@Service
class TriageQueries {

	private static final int MAX_SIZE = 100;

	private final CallerLookup callers;

	private final TicketQueries tickets;

	private final TriageStates states;

	private final TriageModes modes;

	private final OrganizationAccess organizations;

	private final TriageTally tally;

	private final TriageProperties properties;

	TriageQueries(CallerLookup callers, TicketQueries tickets, TriageStates states, TriageModes modes,
			OrganizationAccess organizations, TriageTally tally, TriageProperties properties) {
		this.callers = callers;
		this.tickets = tickets;
		this.states = states;
		this.modes = modes;
		this.organizations = organizations;
		this.tally = tally;
		this.properties = properties;
	}

	/// The triage of the ticket `reference`, which is [TicketTriage#NONE] for a ticket raised before triage existed;
	/// empty when there is no such ticket or the caller is a customer, which the caller must not tell apart.
	Optional<TicketTriage> find(UUID callerId, String reference) {
		var caller = callers.current(callerId);
		if (!(caller instanceof Caller.Support)) {
			return Optional.empty();
		}
		// Support staff see every ticket, and a triage state exists only with its ticket, so the ticket is read only
		// to tell one without triage from one that does not exist.
		return states.find(reference, () -> personsValues(caller, reference))
				.or(() -> tickets.find(caller, reference).map(_ -> TicketTriage.NONE));
	}

	/// One page of the review queue, the proposal that has waited longest first; with a `teamId`, only the proposals
	/// for that team.
	ReviewQueuePage reviewQueue(UUID callerId, @Nullable UUID teamId, int page, int size) {
		var caller = supportStaff(callerId);
		requirePage(page, size);
		var awaiting = states.awaitingReview(teamId, page, size);
		var tickets = tickets(caller, awaiting.items().stream().map(Awaiting::reference).toList());
		return new ReviewQueuePage(awaiting.items().stream()
				.map(entry -> new ReviewQueuePage.Entry(tickets.get(entry.reference()), entry.proposal(),
						entry.reviewer()))
				.toList(), awaiting.total());
	}

	/// One page of the failed triages, the one that failed last first.
	FailedTriagePage failed(UUID callerId, int page, int size) {
		var caller = supportStaff(callerId);
		requirePage(page, size);
		var failed = states.failed(page, size);
		var tickets = tickets(caller, failed.items().stream().map(Failed::reference).toList());
		return new FailedTriagePage(failed.items().stream()
				.map(entry -> new FailedTriagePage.Entry(tickets.get(entry.reference()), entry.failureReason(),
						entry.failedAt()))
				.toList(), failed.total());
	}

	TriageCounts counts(UUID callerId) {
		supportStaff(callerId);
		return states.counts();
	}

	/// The ceiling and every organization by name with the mode it is in and the mode that applies to it.
	OrganizationModes modes(UUID callerId) {
		var caller = supportStaff(callerId);
		var stored = modes.stored();
		var ceiling = modes.ceiling();
		return new OrganizationModes(ceiling, organizations.visibleTo(caller).stream()
				.map(organization -> OrganizationModes.Entry.of(new NamedRef(organization.id(), organization.name()),
						stored.getOrDefault(organization.id(), TriageModes.UNSET), ceiling))
				.toList());
	}

	/// How the proposals of every organization are doing, by organization name, per prompt version.
	///
	/// A shadow proposal is compared with what a person decided by reading its ticket's audit history, the ticket
	/// package having no read of many histories: one ticket is read for each ticket with a shadow proposal, however many
	/// proposals it has, on every call. Triage ADR 0010 records why, and when that stops being acceptable.
	TriageNumbers numbers(UUID callerId) {
		var caller = supportStaff(callerId);
		var persons = new HashMap<String, Optional<PersonsValues>>();
		var shadowed = tally.shadowProposals().stream()
				.map(proposal -> new TriageNumbers.Shadowed(proposal.organizationId(), proposal.promptVersion(),
						proposal.madeAt(), proposal.withReviewReason(), proposal.category(), proposal.priority(),
						proposal.team(),
						persons.computeIfAbsent(proposal.reference(), reference -> personsValues(caller, reference))
								.orElse(null)))
				.toList();
		return TriageNumbers.of(organizations.visibleTo(caller).stream()
				.map(organization -> new NamedRef(organization.id(), organization.name()))
				.toList(), tally.count(), shadowed);
	}

	/// One page of the history of mode changes, the latest first.
	TriageModeChanges modeChanges(UUID callerId, int page, int size) {
		supportStaff(callerId);
		requirePage(page, size);
		return modes.changes(page, size);
	}

	/// What a person first decided on the ticket `reference`, read from its audit history; empty when there is no such
	/// ticket or no person has decided yet.
	private Optional<PersonsValues> personsValues(Caller caller, String reference) {
		return tickets.find(caller, reference)
				.flatMap(ticket -> PersonsValues.of(ticket.summary(), ticket.history(), properties.accountId()));
	}

	private Caller supportStaff(UUID callerId) {
		var caller = callers.current(callerId);
		if (!(caller instanceof Caller.Support)) {
			throw TriageProblems.notFound();
		}
		return caller;
	}

	/// The tickets of a page's entries by reference, read in one query: a triage state exists only with its ticket,
	/// and support staff see every ticket.
	private Map<String, TicketSummary> tickets(Caller caller, List<String> references) {
		return tickets.summaries(caller, references).stream()
				.collect(Collectors.toMap(TicketSummary::reference, Function.identity()));
	}

	private static void requirePage(int page, int size) {
		var errors = new ArrayList<FieldError>();
		if (page < 0) {
			errors.add(new FieldError("page", "page.invalid", "Must be 0 or more."));
		}
		if (size < 1 || size > MAX_SIZE) {
			errors.add(new FieldError("size", "size.invalid", "Must be between 1 and " + MAX_SIZE + "."));
		}
		Validations.throwIfInvalid(errors);
	}

}
