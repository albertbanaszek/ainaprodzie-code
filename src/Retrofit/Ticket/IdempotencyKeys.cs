using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Retrofit.Platform;

namespace Retrofit.Ticket;

/// `Idempotency-Key` claims for create and comment, scoped per user. A request claims its key inside the command's
/// transaction before writing and fills in the outcome after it, so a refusal rolls the claim back and only successful
/// writes are remembered.
internal sealed partial class IdempotencyKeys(JsonSerializerOptions json)
{
    public const string Header = "Idempotency-Key";

    [GeneratedRegex(@"\A[\x21-\x7E]{1,255}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VisibleAscii();

    /// An absent key is valid: the request is then simply not idempotent.
    public static void Validate(List<FieldError> errors, string? key)
    {
        if (key is not null && !VisibleAscii().IsMatch(key))
        {
            errors.Add(new FieldError(Header, "idempotencyKey.invalid", "Must be 1 to 255 visible ASCII characters."));
        }
    }

    /// The hex SHA-256 of `[operation, reference, ...fields]` written as a JSON array, so neither the request's JSON
    /// layout nor a value that spans a field boundary (`"a"`, `"b c"` against `"a b"`, `"c"`) can make two requests
    /// look alike. `fields` are the normalized values in a fixed order.
    public string RequestHash(string operation, string? reference, params object?[] fields)
    {
        var canonical = new List<object?> { operation, reference };
        canonical.AddRange(fields);
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, json)));
    }

    /// Claims `key` for this request, or returns the outcome to replay when an earlier request of the same user with
    /// the same hash already succeeded under it. Null means this request owns the key and must `Fill` it after its
    /// write. A key held by an uncommitted request makes Postgres wait here until that request ends: a commit then
    /// reads as an existing key, a rollback lets this claim through.
    public async Task<Replay?> Claim(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId,
        string key, string requestHash, DateTimeOffset now, CancellationToken ct = default)
    {
        var claimed = await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO idempotency_key (user_id, key, request_hash, created_at)
            VALUES (@userId, @key, @requestHash, @createdAt)
            ON CONFLICT (user_id, key) DO NOTHING
            """,
            new { userId, key, requestHash, createdAt = now }, transaction, cancellationToken: ct));
        if (claimed == 1)
        {
            return null;
        }

        var earlier = await connection.QuerySingleAsync<StoredRow>(new CommandDefinition(
            """
            SELECT k.request_hash AS RequestHash, t.number AS Number
            FROM idempotency_key k
            JOIN ticket t ON t.id = k.ticket_id
            WHERE k.user_id = @userId AND k.key = @key
            """,
            new { userId, key }, transaction, cancellationToken: ct));
        if (earlier.RequestHash != requestHash)
        {
            throw TicketProblems.KeyReused();
        }

        return new Replay(new TicketReference(earlier.Number).ToString());
    }

    /// Records the outcome of the write that owns `key`, in the same transaction as the claim.
    public async Task Fill(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, string key,
        Guid ticketId, Guid? commentId, int responseStatus, CancellationToken ct = default) =>
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE idempotency_key SET ticket_id = @ticketId, comment_id = @commentId, response_status = @status
            WHERE user_id = @userId AND key = @key
            """,
            new { ticketId, commentId, status = responseStatus, userId, key }, transaction, cancellationToken: ct));

    /// The ticket a successful request under the key wrote to; a replay answers it as it is now.
    public sealed record Replay(string Reference);

    private sealed class StoredRow
    {
        public string RequestHash { get; set; } = "";

        public long Number { get; set; }
    }
}
