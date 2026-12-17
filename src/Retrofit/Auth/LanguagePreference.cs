using System.Data;
using Npgsql;
using Retrofit.Platform;

namespace Retrofit.Auth;

internal sealed class LanguagePreference(NpgsqlDataSource dataSource, UserRepository users)
{
    private static readonly IReadOnlyList<string> Languages = Enum.GetNames<Language>();

    public async Task Change(Guid userId, string? language, CancellationToken ct = default)
    {
        List<FieldError> errors = [];
        var value = Validations.RequireAllowed(errors, "language", language, Languages);
        Validations.ThrowIfInvalid(errors);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (await users.UpdateLanguage(connection, transaction, userId, Enum.Parse<Language>(value!), ct) == 0)
        {
            throw AuthProblems.Unauthenticated();
        }

        await transaction.CommitAsync(ct);
    }
}
