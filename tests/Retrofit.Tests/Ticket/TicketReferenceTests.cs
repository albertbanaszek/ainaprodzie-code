using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

public class TicketReferenceTests
{
    [Fact]
    public void ParsesCaseInsensitively()
    {
        Assert.Equal(new TicketReference(12), TicketReference.Parse("ret-12"));
    }

    [Fact]
    public void MoreThanEighteenDigitsIsNotFound()
    {
        var reference = "RET-1234567890123456789";

        Assert.Null(TicketReference.Parse(reference));
        var problem = TicketProblems.NotFound(reference);
        Assert.Equal(404, problem.Status);
        Assert.Equal("ticket/not-found", problem.Slug);
    }

    [Fact]
    public void FormatsAsRetDashNumber()
    {
        Assert.Equal("RET-1042", new TicketReference(1042).ToString());
    }
}
