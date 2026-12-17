using System.Data.Common;
using Dapper;
using Npgsql;

namespace Retrofit.Auth;

internal sealed record UserRecord(
    Guid Id, string Email, string DisplayName, string PasswordHash, IReadOnlyList<Role> Roles, bool Enabled, Language Language);

/// The `app_user` rows the auth code reads and the one column it writes.
internal sealed class UserRepository(NpgsqlDataSource dataSource, TimeProvider clock)
{
    private const string SelectUser =
        """
        SELECT id AS Id, email AS Email, display_name AS DisplayName, password_hash AS PasswordHash,
               roles AS Roles, enabled AS Enabled, language AS Language
        FROM app_user
        """;

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Email { get; set; } = "";

        public string DisplayName { get; set; } = "";

        public string PasswordHash { get; set; } = "";

        public string[] Roles { get; set; } = [];

        public bool Enabled { get; set; }

        public string Language { get; set; } = "";

        public UserRecord ToRecord() => new(
            Id, Email, DisplayName, PasswordHash, Roles.Select(Enum.Parse<Role>).ToList(), Enabled, Enum.Parse<Language>(Language));
    }

    public async Task<UserRecord?> FindByEmail(string email, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            SelectUser + " WHERE lower(email) = lower(@email)", new { email }, cancellationToken: ct));
        return row?.ToRecord();
    }

    public async Task<UserRecord?> FindById(Guid id, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            SelectUser + " WHERE id = @id", new { id }, cancellationToken: ct));
        return row?.ToRecord();
    }

    /// The number of rows changed: 0 when the user no longer exists.
    public Task<int> UpdateLanguage(DbConnection connection, DbTransaction transaction, Guid id, Language language, CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition(
            "UPDATE app_user SET language = @language, updated_at = @now WHERE id = @id",
            new { language = language.ToString(), now = clock.GetUtcNow(), id },
            transaction,
            cancellationToken: ct));
}
