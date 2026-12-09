package app.retrofit.triage;

import java.time.Clock;
import java.util.UUID;

import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.organization.Caller;
import app.retrofit.organization.CallerLookup;
import app.retrofit.organization.OrganizationAccess;
import app.retrofit.ticket.NamedRef;

/// The write side of the triage mode and the ceiling, and the one place that says who writes it: support staff only, any of them
/// (triage ADR 0009). To a customer the modes do not exist, like the review queue.
@Service
class TriageModeCommands {

	private final CallerLookup callers;

	private final OrganizationAccess organizations;

	private final TriageModes modes;

	private final Clock clock;

	TriageModeCommands(CallerLookup callers, OrganizationAccess organizations, TriageModes modes, Clock clock) {
		this.callers = callers;
		this.organizations = organizations;
		this.modes = modes;
		this.clock = clock;
	}

	/// Sets the mode of the organization as the signed-in `callerId`, from the next read of it on, and answers what
	/// the organization is in then.
	@Transactional
	OrganizationModes.Entry change(UUID callerId, UUID organizationId, TriageMode mode) {
		var support = support(callerId);
		var organization = organizations.visibleTo(support).stream()
				.filter(candidate -> candidate.id().equals(organizationId))
				.findFirst()
				.orElseThrow(TriageProblems::organizationNotFound);
		modes.change(organizationId, support.id(), mode, clock.instant());
		return OrganizationModes.Entry.of(new NamedRef(organization.id(), organization.name()), mode,
				modes.ceiling());
	}

	/// Sets the ceiling over every organization's mode as the signed-in `callerId`, from the next read of it on, and
	/// answers it.
	@Transactional
	TriageMode changeCeiling(UUID callerId, TriageMode mode) {
		modes.changeCeiling(support(callerId).id(), mode, clock.instant());
		return mode;
	}

	private Caller.Support support(UUID callerId) {
		if (callers.current(callerId) instanceof Caller.Support support) {
			return support;
		}
		throw TriageProblems.notFound();
	}

}
