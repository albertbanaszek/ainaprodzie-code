using Retrofit.Ticket;
using static Retrofit.Ticket.TicketStatus;

namespace Retrofit.Tests.Ticket;

/// The moves support staff may make, as ADR 0004 lists them.
public class TicketStatusTests
{
    [Fact]
    public void SupportMovesFollowTheLifecycle()
    {
        var allowed = new Dictionary<TicketStatus, TicketStatus[]>
        {
            [NEW] = [IN_PROGRESS, WAITING_FOR_CUSTOMER, RESOLVED],
            [IN_PROGRESS] = [WAITING_FOR_CUSTOMER, RESOLVED],
            [WAITING_FOR_CUSTOMER] = [IN_PROGRESS, RESOLVED],
            [RESOLVED] = [IN_PROGRESS],
            [CLOSED] = [],
        };

        foreach (var from in Enum.GetValues<TicketStatus>())
        {
            var targets = Enum.GetValues<TicketStatus>().Where(target => from.CanMoveTo(target));
            Assert.True(allowed[from].ToHashSet().SetEquals(targets), $"from {from}");
        }
    }
}
