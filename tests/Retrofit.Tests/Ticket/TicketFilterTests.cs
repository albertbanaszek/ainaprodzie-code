using Retrofit.Platform;
using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

/// The checks `TicketFilter` makes on its own, for every caller. A year outside 1 to 9999 cannot be held by a
/// `DateTimeOffset`, so those cases pass the binder's `*OutOfRange` flags to `Validate`.
public class TicketFilterTests
{
    private static readonly DateTimeOffset Noon = DateTimeOffset.Parse("2026-10-14T12:00:00Z");

    [Fact]
    public void CreationRangeThatStartsAfterItEndsIsAValidationProblem()
    {
        var codes = ValidationCodes(() => new TicketFilter(createdFrom: Noon, createdTo: Noon.AddSeconds(-1)));

        Assert.Equal(["createdTo.invalid"], codes);
    }

    [Fact]
    public void InstantsOutsideTheYearsOneTo9999AreAValidationProblemNamingTheField()
    {
        var codes = ValidationCodes(() => Check(null, null, null, true, true, true));

        Assert.Equal(["createdFrom.invalid", "createdTo.invalid", "deadlineBefore.invalid"], codes.Order());
    }

    [Fact]
    public void AnInvertedCreationRangeIsReportedNextToAnUnstorableDeadline()
    {
        var codes = ValidationCodes(() => Check(Noon, Noon.AddSeconds(-1), null, false, false, true));

        Assert.Equal(["createdTo.invalid", "deadlineBefore.invalid"], codes.Order());
    }

    [Fact]
    public void AnUnstorableRangeBoundIsReportedAloneRatherThanAsAnInvertedRange()
    {
        var codes = ValidationCodes(() => Check(null, Noon, null, true, false, false));

        Assert.Equal(["createdFrom.invalid"], codes);
    }

    private static void Check(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset? deadline, bool fromOut, bool toOut, bool deadlineOut)
    {
        var errors = new List<FieldError>();
        TicketFilter.Validate(errors, from, to, deadline, fromOut, toOut, deadlineOut);
        Validations.ThrowIfInvalid(errors);
    }

    private static List<string> ValidationCodes(Action call)
    {
        var problem = Assert.Throws<ProblemException>(call);
        Assert.Equal("validation", problem.Slug);
        return problem.Errors.Select(e => e.Code).ToList();
    }
}
