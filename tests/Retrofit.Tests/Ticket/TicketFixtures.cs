using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Primitives;
using Npgsql;

namespace Retrofit.Tests.Ticket;

internal sealed record InsertedTicket(Guid Id, string Reference, DateTimeOffset CreatedAt);

/// Inserts organizations, teams, accounts and tickets straight into the schema for read suites. Names carry a random
/// suffix, so suites sharing the test database never collide on unique names.
internal sealed class TicketFixtures(NpgsqlDataSource dataSource)
{
    /// Every fixture account signs in with this password (`{noop}` hash, which the delegating encoder accepts).
    public const string Password = "x";

    public Task<Guid> Organization() => Organization(TimeSpan.FromHours(4));

    public async Task<Guid> Organization(TimeSpan firstResponseSla)
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organization (id, name, first_response_sla_minutes, created_at, updated_at)
            VALUES (@id, @name, @sla, now(), now())
            """,
            new { id, name = "Organization " + Suffix(), sla = (int)firstResponseSla.TotalMinutes });
        return id;
    }

    public async Task<Guid> Team()
    {
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO team (id, name, description, created_at, updated_at)
            VALUES (@id, @name, 'Test team', now(), now())
            """,
            new { id, name = "Team " + Suffix() });
        return id;
    }

    public Task<Guid> Customer(Guid organizationId) => User("USER", organizationId, null);

    public Task<Guid> Support(Guid teamId) => User("SUPPORT", null, teamId);

    /// A second enabled support account in `teamId` with the display name of `supportId`; display names are not unique.
    public async Task<Guid> Namesake(Guid supportId, Guid teamId)
    {
        var id = await Support(teamId);
        await dataSource.Execute(
            "UPDATE app_user SET display_name = (SELECT display_name FROM app_user WHERE id = @supportId) WHERE id = @id",
            new { supportId, id });
        return id;
    }

    /// A support account that can no longer sign in or be assigned, still a member of `teamId`.
    public async Task<Guid> DisabledSupport(Guid teamId)
    {
        var id = await Support(teamId);
        await dataSource.Execute("UPDATE app_user SET enabled = false WHERE id = @id", new { id });
        return id;
    }

    /// The display name audit entries record for an assignee.
    public async Task<string> DisplayName(Guid userId)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<string>("SELECT display_name FROM app_user WHERE id = @id", new { id = userId });
    }

    /// The name audit entries record for a team.
    public async Task<string> TeamName(Guid teamId)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<string>("SELECT name FROM team WHERE id = @id", new { id = teamId });
    }

    public NewTicket Ticket(Guid authorId) => new(dataSource, authorId);

    public async Task Comment(Guid ticketId, Guid authorId, bool internalNote, string body, DateTimeOffset createdAt)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_comment (id, ticket_id, author_id, internal, body, created_at)
            VALUES (@id, @ticketId, @authorId, @internalNote, @body, @createdAt)
            """,
            new { id = Guid.NewGuid(), ticketId, authorId, internalNote, body, createdAt });
    }

    public async Task Link(Guid ticketId, Guid linkedTicketId, string type, Guid createdBy)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_link (id, ticket_id, linked_ticket_id, type, created_by, created_at)
            VALUES (@id, @ticketId, @linkedTicketId, @type, @createdBy, now())
            """,
            new { id = Guid.NewGuid(), ticketId, linkedTicketId, type, createdBy });
    }

    public async Task Audit(Guid ticketId, Guid actorId, DateTimeOffset changedAt, string field, string? oldValue, string? newValue)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO ticket_audit_entry (id, ticket_id, actor_id, changed_at, field, old_value, new_value)
            VALUES (@id, @ticketId, @actorId, @changedAt, @field, @oldValue, @newValue)
            """,
            new { id = Guid.NewGuid(), ticketId, actorId, changedAt, field, oldValue, newValue });
    }

    /// Sets a ticket's creation time directly, for instants no fixture helper reaches.
    public async Task SetCreatedAt(Guid ticketId, string timestamptzLiteral)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE ticket SET created_at = CAST(@at AS timestamptz) WHERE id = @id",
            new { id = ticketId, at = timestamptzLiteral });
    }

    private async Task<Guid> User(string role, Guid? organizationId, Guid? teamId)
    {
        var id = Guid.NewGuid();
        var suffix = Suffix();
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO app_user (id, email, display_name, password_hash, roles, organization_id, team_id, language,
                                  created_at, updated_at)
            VALUES (@id, @email, @displayName, @passwordHash, ARRAY[@role]::text[], @organizationId, @teamId, 'en',
                    now(), now())
            """,
            new
            {
                id,
                email = "person-" + suffix + "@tickets.test",
                displayName = "Person " + suffix,
                passwordHash = "{noop}x",
                role,
                organizationId,
                teamId,
            });
        return id;
    }

    private static string Suffix() => Random.Shared.Next().ToString("x8");

    /// A ticket by a customer of its organization, created an hour ago, untriaged, unanswered and open unless told
    /// otherwise.
    internal sealed class NewTicket(NpgsqlDataSource dataSource, Guid authorId)
    {
        private string _title = "Ticket " + Suffix();
        private string _description = "Something does not work.";
        private string _status = "NEW";
        private string _priority = "NORMAL";
        private string? _category;
        private Guid? _teamId;
        private Guid? _assigneeId;
        private string? _resolution;
        private DateTimeOffset _createdAt = Now() - TimeSpan.FromHours(1);
        private DateTimeOffset? _firstResponseAt;
        private DateTimeOffset? _closedAt;
        private DateTimeOffset? _updatedAt;
        private long _version;

        public NewTicket Title(string title)
        {
            _title = title;
            return this;
        }

        public NewTicket Description(string description)
        {
            _description = description;
            return this;
        }

        public NewTicket Status(string status)
        {
            _status = status;
            return this;
        }

        public NewTicket Priority(string priority)
        {
            _priority = priority;
            return this;
        }

        public NewTicket Category(string category)
        {
            _category = category;
            return this;
        }

        public NewTicket Team(Guid teamId)
        {
            _teamId = teamId;
            return this;
        }

        public NewTicket Assignee(Guid assigneeId)
        {
            _assigneeId = assigneeId;
            return this;
        }

        public NewTicket Resolution(string resolution)
        {
            _resolution = resolution;
            return this;
        }

        public NewTicket CreatedAgo(TimeSpan age)
        {
            _createdAt = Now() - age;
            return this;
        }

        public NewTicket AnsweredAfter(TimeSpan waitingTime)
        {
            _firstResponseAt = _createdAt + waitingTime;
            return this;
        }

        public NewTicket ClosedAfter(TimeSpan age)
        {
            _status = "CLOSED";
            _closedAt = _createdAt + age;
            return this;
        }

        public NewTicket UpdatedAgo(TimeSpan age)
        {
            _updatedAt = Now() - age;
            return this;
        }

        public NewTicket Version(long version)
        {
            _version = version;
            return this;
        }

        public async Task<InsertedTicket> Insert()
        {
            var id = Guid.NewGuid();
            await using var connection = await dataSource.OpenConnectionAsync();
            var number = await connection.ExecuteScalarAsync<long>(
                """
                INSERT INTO ticket (id, title, description, organization_id, author_id, category, priority, status,
                                    team_id, assignee_id, resolution, created_at, updated_at, first_response_at, closed_at,
                                    version)
                SELECT @id, @title, @description, organization_id, id, CAST(@category AS varchar), @priority, @status,
                       CAST(@teamId AS uuid), CAST(@assigneeId AS uuid), CAST(@resolution AS varchar), @createdAt,
                       @updatedAt, CAST(@firstResponseAt AS timestamptz), CAST(@closedAt AS timestamptz), @version
                FROM app_user WHERE id = @authorId
                RETURNING number
                """,
                new
                {
                    id,
                    title = _title,
                    description = _description,
                    category = _category,
                    priority = _priority,
                    status = _status,
                    teamId = _teamId,
                    assigneeId = _assigneeId,
                    resolution = _resolution,
                    createdAt = _createdAt,
                    updatedAt = _updatedAt ?? _createdAt,
                    firstResponseAt = _firstResponseAt,
                    closedAt = _closedAt,
                    version = _version,
                    authorId,
                });
            return new InsertedTicket(id, "RET-" + number, _createdAt);
        }

        /// The current instant at the microsecond precision the database keeps.
        private static DateTimeOffset Now() => new(DateTime.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
    }
}

/// What an HTTP call answered: the status, the two headers the ticket rules speak through and the JSON body, when it has one.
internal sealed record Reply(HttpStatusCode Status, string? ETag, string? Location, JsonElement Body)
{
    public JsonElement this[string name] => Body.GetProperty(name);

    public string? Type => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("type", out var type) ? type.GetString() : null;

    public IReadOnlyList<JsonElement> List(string name) => Body.GetProperty(name).EnumerateArray().ToList();

    /// The `field code` pair of every error of a validation problem.
    public IReadOnlyList<(string? Field, string? Code)> Errors =>
        List("errors").Select(error => (error.GetProperty("field").GetString(), error.GetProperty("code").GetString())).ToList();

    /// True when the body has the property with a JSON null (what `containsEntry(name, null)` means).
    public static bool IsNull(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Null;
}

/// The requests of the ticket HTTP suites: a client that keeps no cookies, with the session and CSRF headers set by hand as the
/// SPA does, and bodies written as the raw JSON the test means.
internal sealed class TicketHttp(RetrofitFactory factory) : IDisposable
{
    private readonly HttpClient _client = factory.Http();

    public void Dispose() => _client.Dispose();

    /// Signs the fixture account in and returns its `SESSION` cookie value.
    public async Task<string> Login(Guid userId) =>
        await factory.Login(await factory.Scalar<string>("SELECT email FROM app_user WHERE id = @id", new { id = userId }), TicketFixtures.Password);

    public Task<CsrfPair> PrimeCsrf() => factory.PrimeCsrf();

    /// A read: the session cookie alone, no CSRF pair.
    public Task<Reply> Get(string? session, string uri) => Send(HttpMethod.Get, uri, session, withoutCsrf: true);

    /// A write with a fresh CSRF pair, or the given one so concurrent calls share it; `withoutCsrf` sends neither cookie nor header.
    public async Task<Reply> Send(
        HttpMethod method, string uri, string? session, string? json = null, string? ifMatch = null,
        string? idempotencyKey = null, CsrfPair? csrf = null, bool withoutCsrf = false)
    {
        var pair = withoutCsrf ? null : csrf ?? await AuthClient.PrimeCsrf(_client);
        var cookie = string.Join("; ", new[] { pair?.Cookie, session is null ? null : "SESSION=" + session }.Where(part => part is not null));
        if (idempotencyKey == "")
        {
            return await SendWithEmptyKey(method, uri, cookie, pair, json, ifMatch);
        }

        using var request = AuthClient.Request(method, uri, cookie.Length == 0 ? null : cookie, pair?.Header, json);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement body = default;
        if (text.Length > 0)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                body = document.RootElement.Clone();
            }
            catch (JsonException)
            {
            }
        }

        var eTag = AuthClient.Header(response, "ETag");
        return new Reply(response.StatusCode, eTag.Length == 0 ? null : eTag, response.Headers.Location?.OriginalString, body);
    }

    /// `HttpClient` drops a header whose value is empty, so a request that must carry an empty `Idempotency-Key` goes to the
    /// test server directly, where the header reaches the application as sent.
    private async Task<Reply> SendWithEmptyKey(HttpMethod method, string uri, string cookie, CsrfPair? pair, string? json, string? ifMatch)
    {
        var context = await factory.Host.Server.SendAsync(http =>
        {
            http.Request.Method = method.Method;
            http.Request.Path = uri;
            http.Request.Headers.Cookie = cookie;
            if (pair is not null)
            {
                http.Request.Headers["X-XSRF-TOKEN"] = pair.Header;
            }

            if (ifMatch is not null)
            {
                http.Request.Headers["If-Match"] = ifMatch;
            }

            http.Request.Headers["Idempotency-Key"] = new StringValues("");
            if (json is not null)
            {
                http.Request.ContentType = "application/json";
                http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
            }
        });
        using var reader = new StreamReader(context.Response.Body);
        var text = await reader.ReadToEndAsync();
        using var document = JsonDocument.Parse(text);
        var headers = context.Response.Headers;
        return new Reply(
            (HttpStatusCode)context.Response.StatusCode,
            headers.ETag.Count == 0 ? null : headers.ETag.ToString(),
            headers.Location.Count == 0 ? null : headers.Location.ToString(),
            document.RootElement.Clone());
    }

    /// Runs the calls at once, released together, and answers them in order.
    public static async Task<IReadOnlyList<Reply>> InParallel(IEnumerable<Func<Task<Reply>>> calls)
    {
        var start = new TaskCompletionSource();
        var running = calls.Select(call => Task.Run(async () =>
        {
            await start.Task;
            return await call();
        })).ToList();
        start.SetResult();
        return await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// The JSON text of an object, as a test would write the body.
    public static string Json(object body) => JsonSerializer.Serialize(body);
}

/// The assertions the ticket HTTP suites repeat: the problem types and validation errors the API answers with.
internal static class TicketAsserts
{
    public const string Problems = "https://retrofit.app/problems/";

    public static void Problem(Reply reply, HttpStatusCode status, string type)
    {
        Assert.Equal(status, reply.Status);
        Assert.Equal(Problems + type, reply.Type);
    }

    /// A validation problem naming `field` with `code`, among others when it names more.
    public static void Validation(Reply reply, string field, string code)
    {
        Problem(reply, HttpStatusCode.UnprocessableEntity, "validation");
        Assert.Contains((field, code), reply.Errors.Select(error => (error.Field, error.Code)).ToList());
    }

    /// A validation problem naming exactly these `field code` pairs, in any order.
    public static void ValidationExactly(Reply reply, params string[] fieldCodes)
    {
        Problem(reply, HttpStatusCode.UnprocessableEntity, "validation");
        Assert.Equal(fieldCodes.Order().ToList(), reply.Errors.Select(error => error.Field + " " + error.Code).Order().ToList());
    }

    /// The body the problem handling answers for any unreadable request body.
    public static void Malformed(Reply reply)
    {
        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(Problems + "malformed-request", reply.Type);
        Assert.Equal("Malformed request", reply["title"].GetString());
        Assert.Equal(400, reply["status"].GetInt32());
        Assert.Equal("The request body could not be read.", reply["detail"].GetString());
        Assert.Equal(0, reply["errors"].GetArrayLength());
    }

    public static void Modified(Reply reply, string currentTag)
    {
        Assert.Equal(HttpStatusCode.PreconditionFailed, reply.Status);
        Assert.Equal(Problems + "ticket/modified", reply.Type);
        Assert.Equal(currentTag, reply.ETag);
    }

    public static void KeyReused(Reply reply)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reply.Status);
        Assert.Equal(Problems + "idempotency/key-reused", reply.Type);
    }

    public static void NotFound(Reply reply, string reference)
    {
        Problem(reply, HttpStatusCode.NotFound, "ticket/not-found");
        Assert.Equal("There is no ticket " + reference + " you can see.", reply["detail"].GetString());
    }

    /// The same items in any order.
    public static void SameItems<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        var expectedItems = expected.ToList();
        var actualItems = actual.ToList();
        Assert.Equal(expectedItems.Count, actualItems.Count);
        foreach (var item in expectedItems)
        {
            Assert.Contains(item, actualItems);
        }
    }
}

/// Reads and writes against the test database for the assertions on what the server stored.
internal static class TicketDb
{
    public static async Task Execute(this NpgsqlDataSource dataSource, string sql, object? parameters = null)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(sql, parameters);
    }

    public static async Task<List<T>> Query<T>(this NpgsqlDataSource dataSource, string sql, object? parameters, Func<IDataRecord, T> map)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        using var reader = await connection.ExecuteReaderAsync(sql, parameters);
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static async Task<T> One<T>(this NpgsqlDataSource dataSource, string sql, object? parameters, Func<IDataRecord, T> map) =>
        (await dataSource.Query(sql, parameters, map)).Single();

    public static async Task<long> Count(this NpgsqlDataSource dataSource, string sql, object? parameters = null)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql, parameters);
    }

    public static string? Text(this IDataRecord record, string column) =>
        record.IsDBNull(record.GetOrdinal(column)) ? null : record.GetString(record.GetOrdinal(column));

    public static Guid Id(this IDataRecord record, string column) => record.GetGuid(record.GetOrdinal(column));

    public static Guid? IdOrNull(this IDataRecord record, string column) =>
        record.IsDBNull(record.GetOrdinal(column)) ? null : record.GetGuid(record.GetOrdinal(column));

    public static long Long(this IDataRecord record, string column) => record.GetInt64(record.GetOrdinal(column));

    public static bool Flag(this IDataRecord record, string column) => record.GetBoolean(record.GetOrdinal(column));

    public static DateTime Time(this IDataRecord record, string column) => record.GetDateTime(record.GetOrdinal(column));

    public static DateTime? TimeOrNull(this IDataRecord record, string column) =>
        record.IsDBNull(record.GetOrdinal(column)) ? null : record.GetDateTime(record.GetOrdinal(column));
}
