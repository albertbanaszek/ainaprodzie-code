package app.retrofit.triage;

import java.time.Clock;

import org.springframework.context.event.EventListener;
import org.springframework.stereotype.Component;
import org.springframework.transaction.annotation.Propagation;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.ticket.TicketRaised;

/// Starts a ticket's triage when it is raised (triage ADR 0002). It runs inside the transaction that inserts the
/// ticket, so the ticket and its triage state exist together or not at all, and a stop right after the commit loses
/// no ticket's triage.
@Component
class TicketRaisedListener {

	private final TriageStates states;

	private final Clock clock;

	TicketRaisedListener(TriageStates states, Clock clock) {
		this.states = states;
		this.clock = clock;
	}

	@EventListener
	@Transactional(propagation = Propagation.MANDATORY)
	void ticketRaised(TicketRaised raised) {
		states.create(raised.ticketId(), raised.reference(), clock.instant());
	}

}
