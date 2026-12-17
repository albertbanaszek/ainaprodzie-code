using Retrofit.Organization;
using Retrofit.Platform;
using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

/// The `Idempotency-Key` header and the claim a create makes under it.
[Collection("retrofit")]
public class IdempotencyKeysTests(RetrofitFactory factory)
{
    private readonly TicketFixtures _fixtures = new(factory.DataSource);
    private readonly TicketCommands _commands = Commands(factory);

    internal static TicketCommands Commands(RetrofitFactory factory)
    {
        var callers = new CallerLookup(factory.DataSource);
        return new TicketCommands(factory.DataSource, new TicketRepository(), callers,
            new TicketQueries(factory.DataSource, callers, TimeProvider.System),
            new IdempotencyKeys(Json.Options), TimeProvider.System);
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("!~", true)]
    [InlineData("0123456789abcdef", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("tab\t", false)]
    [InlineData("ends-in-newline\n", false)]
    [InlineData("\u007f", false)]
    [InlineData("zażółć", false)]
    public void TheHeaderMustBeOneTo255VisibleAsciiCharacters(string key, bool valid)
    {
        var errors = new List<FieldError>();

        IdempotencyKeys.Validate(errors, key);

        Assert.Equal(valid, errors.Count == 0);
        Assert.All(errors, error => Assert.Equal(new FieldError("Idempotency-Key", "idempotencyKey.invalid",
            "Must be 1 to 255 visible ASCII characters."), error));
        Assert.Empty(Check(new string('k', 255)));
        Assert.Single(Check(new string('k', 256)));
        Assert.Empty(Check(null));
    }

    [Fact]
    public async Task ARetryWithTheSameBodyReplaysTheFirstResponse()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var key = "retry-" + Guid.NewGuid();

        var first = await _commands.Create(customer, "  Cannot log in  ", "Since Monday.", "BUG", key);
        var retry = await _commands.Create(customer, "Cannot log in", "Since Monday.", "BUG", key);

        Assert.Equal(first.Summary.Reference, retry.Summary.Reference);
        Assert.Equal("Cannot log in", retry.Summary.Title);
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        Assert.Equal(1, await Dapper.SqlMapper.ExecuteScalarAsync<int>(connection,
            "SELECT count(*) FROM ticket WHERE author_id = @customer", new { customer }));
    }

    [Fact]
    public async Task TheSameKeyWithAnotherBodyIsKeyReused()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var key = "retry-" + Guid.NewGuid();
        await _commands.Create(customer, "Cannot log in", "Since Monday.", null, key);

        var refusal = await Assert.ThrowsAsync<ProblemException>(
            () => _commands.Create(customer, "Cannot log in", "Since Tuesday.", null, key));

        Assert.Equal(422, refusal.Status);
        Assert.Equal("idempotency/key-reused", refusal.Slug);
    }

    private static List<FieldError> Check(string? key)
    {
        var errors = new List<FieldError>();
        IdempotencyKeys.Validate(errors, key);
        return errors;
    }
}
