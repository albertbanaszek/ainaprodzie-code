package app.retrofit.ticket;

import java.util.UUID;

/// A customer raised a ticket. Published inside the transaction that inserts it, so a listener that writes shares that
/// transaction: its rows exist together with the ticket or not at all. A replayed `Idempotency-Key` raises nothing
/// and publishes nothing.
///
/// Public because a listener is in another package; the ticket package knows none of them (triage ADR 0002).
public record TicketRaised(UUID ticketId, String reference) {
}
