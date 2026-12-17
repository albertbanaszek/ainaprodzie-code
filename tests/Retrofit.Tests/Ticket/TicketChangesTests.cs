using System.Text.Json;
using Retrofit.Platform;
using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

public class TicketChangesTests
{
    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void AnAbsentFieldAndAnExplicitNullStayDistinct()
    {
        var changes = TicketChanges.Read(Body("""{"category":null,"status":"RESOLVED","teamId":null}"""));

        Assert.IsType<TicketChanges.Field<string>.Absent>(changes.Priority);
        Assert.IsType<TicketChanges.Field<string>.Cleared>(changes.Category);
        Assert.Equal("RESOLVED", Assert.IsType<TicketChanges.Field<string>.Present>(changes.Status).Value);
        Assert.IsType<TicketChanges.Field<Guid>.Cleared>(changes.TeamId);
        Assert.IsType<TicketChanges.Field<Guid>.Absent>(changes.AssigneeId);
        Assert.False(changes.IsEmpty);
        Assert.True(TicketChanges.Read(Body("{}")).IsEmpty);
    }

    [Theory]
    [InlineData("""{"status":5}""")]
    [InlineData("""{"resolution":["x"]}""")]
    [InlineData("""{"teamId":"not-a-uuid"}""")]
    [InlineData("""{"assigneeId":"{9826bbcf-22c6-df11-90f2-0026b9831729}"}""")]
    public void AFieldOfTheWrongJsonKindIsAMalformedRequest(string json)
    {
        var problem = Assert.Throws<ProblemException>(() => TicketChanges.Read(Body(json)));

        Assert.Equal(400, problem.Status);
        Assert.Equal("malformed-request", problem.Slug);
    }
}
