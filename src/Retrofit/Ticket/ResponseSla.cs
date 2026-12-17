using System.Text.Json.Serialization;

namespace Retrofit.Ticket;

/// A ticket against its organization's SLA: the waiting time runs from creation to the first response, for a ticket
/// closed without one to its closing, otherwise to now, and the ticket is breached when that end lies past the
/// response deadline.
internal sealed record ResponseSla(DateTimeOffset ResponseDeadline, [property: JsonIgnore] TimeSpan WaitingTime, bool Breached)
{
    /// Waiting time in whole seconds, rounded down as `Duration.toSeconds` does.
    public long WaitingSeconds => Math.DivRem(WaitingTime.Ticks, TimeSpan.TicksPerSecond, out var rest) - (rest < 0 ? 1 : 0);
}
