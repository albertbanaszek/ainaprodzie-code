using Retrofit.Ticket;
using static Retrofit.Ticket.TicketStatus;
using Domain = Retrofit.Ticket.Ticket;

namespace Retrofit.Tests.Ticket;

/// The transitions a command asks of a ticket and the history entries they make.
public class TicketTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-22T10:00:00Z");
    private static readonly DateTimeOffset Earlier = DateTimeOffset.Parse("2026-10-21T10:00:00Z");
    private static readonly NamedRef Billing = new(Guid.NewGuid(), "Billing");
    private static readonly NamedRef Anna = new(Guid.NewGuid(), "Anna");

    [Fact]
    public void ChangesListEveryChangedFieldInHistoryOrder()
    {
        var before = MakeTicket(NEW, null);
        var after = before.WithContent("Charged twice", "Two invoices.")
            .WithFacts(RESOLVED, "Refunded.", TicketPriority.HIGH, TicketCategory.BUG, Billing, Anna);

        Assert.Equal(
            [
                new Domain.Change(AuditedField.TITLE, "Login fails", "Charged twice"),
                new Domain.Change(AuditedField.DESCRIPTION, "Since Monday.", "Two invoices."),
                new Domain.Change(AuditedField.STATUS, "NEW", "RESOLVED"),
                new Domain.Change(AuditedField.RESOLUTION, null, "Refunded."),
                new Domain.Change(AuditedField.PRIORITY, "NORMAL", "HIGH"),
                new Domain.Change(AuditedField.CATEGORY, null, "BUG"),
                new Domain.Change(AuditedField.TEAM, null, "Billing"),
                new Domain.Change(AuditedField.ASSIGNEE, null, "Anna"),
            ],
            before.ChangesTo(after));
    }

    [Fact]
    public void TeamAndAssigneeAreComparedById()
    {
        var before = MakeTicket(IN_PROGRESS, null).WithFacts(IN_PROGRESS, null, TicketPriority.NORMAL, null, Billing, Anna);
        var renamed = before.WithFacts(IN_PROGRESS, null, TicketPriority.NORMAL, null,
            new NamedRef(Billing.Id, "Payments"), new NamedRef(Anna.Id, "Anna K."));

        Assert.Empty(before.ChangesTo(renamed));
    }

    [Fact]
    public void ClosingWithoutAResolutionKeepsTheStoredOne()
    {
        var closed = MakeTicket(RESOLVED, "Refunded.").Closed(null, Now);

        Assert.Equal(CLOSED, closed.Status);
        Assert.Equal("Refunded.", closed.Resolution);
        Assert.Equal(Now, closed.ClosedAt);
    }

    [Fact]
    public void ClosingWithAResolutionReplacesTheStoredOne()
    {
        var closed = MakeTicket(RESOLVED, "Refunded.").Closed("Refunded twice.", Now);

        Assert.Equal("Refunded twice.", closed.Resolution);
    }

    [Fact]
    public void ClosingAClosedTicketKeepsItsClosingTimeAndChangesNothing()
    {
        var closedEarlier = MakeTicket(RESOLVED, "Refunded.").Closed(null, Earlier);

        var closedAgain = closedEarlier.Closed(null, Now);

        Assert.Equal(Earlier, closedAgain.ClosedAt);
        Assert.Empty(closedEarlier.ChangesTo(closedAgain));
    }

    [Fact]
    public void APublicCommentHandsTheTicketToWhoeverActsNext()
    {
        var afterSupportReply = new Dictionary<TicketStatus, TicketStatus>
        {
            [NEW] = IN_PROGRESS, [IN_PROGRESS] = IN_PROGRESS, [WAITING_FOR_CUSTOMER] = WAITING_FOR_CUSTOMER,
            [RESOLVED] = RESOLVED, [CLOSED] = CLOSED,
        };
        var afterCustomerComment = new Dictionary<TicketStatus, TicketStatus>
        {
            [NEW] = NEW, [IN_PROGRESS] = IN_PROGRESS, [WAITING_FOR_CUSTOMER] = IN_PROGRESS,
            [RESOLVED] = IN_PROGRESS, [CLOSED] = CLOSED,
        };

        foreach (var status in Enum.GetValues<TicketStatus>())
        {
            var ticket = MakeTicket(status, null);
            Assert.True(afterSupportReply[status] == ticket.Commented(true, false, Now).Status, $"support reply on {status}");
            Assert.True(afterCustomerComment[status] == ticket.Commented(false, false, Now).Status, $"customer comment on {status}");
        }
    }

    [Fact]
    public void AnInternalNoteChangesNothing()
    {
        foreach (var status in Enum.GetValues<TicketStatus>())
        {
            var ticket = MakeTicket(status, null);
            Assert.True(ticket == ticket.Commented(true, true, Now), $"note on {status}");
        }
    }

    [Fact]
    public void SupportsFirstPublicReplyIsTheFirstResponse()
    {
        var answered = MakeTicket(NEW, null).Commented(true, false, Now);

        Assert.Equal(Now, answered.FirstResponseAt);
        Assert.Equal(Now, answered.Commented(true, false, Now.AddSeconds(60)).FirstResponseAt);
    }

    [Fact]
    public void AReplyOnAClosedTicketIsNoFirstResponse()
    {
        Assert.Null(MakeTicket(CLOSED, null).Commented(true, false, Now).FirstResponseAt);
    }

    [Fact]
    public void ACustomerCommentIsNoFirstResponse()
    {
        Assert.Null(MakeTicket(NEW, null).Commented(false, false, Now).FirstResponseAt);
    }

    private static Domain MakeTicket(TicketStatus status, string? resolution) =>
        new(Guid.NewGuid(), 1042, 0, Guid.NewGuid(), "Login fails", "Since Monday.", status, TicketPriority.NORMAL, null,
            null, null, resolution, null, status == CLOSED ? Earlier : null);
}
