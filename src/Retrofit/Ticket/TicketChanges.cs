using System.Text.Json;
using Retrofit.Platform;

namespace Retrofit.Ticket;

/// A support edit read as a merge patch: each field is absent (keep it), `null` (clear it) or a value. The strings
/// are unchecked; the command validates them against its vocabulary.
internal sealed record TicketChanges(
    TicketChanges.Field<string> Status,
    TicketChanges.Field<string> Priority,
    TicketChanges.Field<string> Category,
    TicketChanges.Field<Guid> TeamId,
    TicketChanges.Field<Guid> AssigneeId,
    TicketChanges.Field<string> Resolution)
{
    /// Whether the edit sends none of its fields.
    public bool IsEmpty =>
        Status is Field<string>.Absent && Priority is Field<string>.Absent && Category is Field<string>.Absent
        && TeamId is Field<Guid>.Absent && AssigneeId is Field<Guid>.Absent && Resolution is Field<string>.Absent;

    /// The six fields of a PATCH body (a JSON object), each read by <see cref="Text"/> or <see cref="Id"/>.
    public static TicketChanges Read(JsonElement body) =>
        new(Text(body, "status"), Text(body, "priority"), Text(body, "category"), Id(body, "teamId"),
            Id(body, "assigneeId"), Text(body, "resolution"));

    /// A field of the PATCH body that must be a string when present. A wrong JSON kind is the same mistake as an
    /// unreadable body and answers the same 400, before the ticket is looked up.
    public static Field<string> Text(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value))
        {
            return new Field<string>.Absent();
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => new Field<string>.Cleared(),
            JsonValueKind.String => new Field<string>.Present(value.GetString()!),
            _ => throw Malformed(name),
        };
    }

    /// As <see cref="Text"/>, for a field that must be a UUID string in its canonical form.
    public static Field<Guid> Id(JsonElement body, string name) => Text(body, name) switch
    {
        Field<string>.Present(var value) when Guid.TryParseExact(value, "D", out var id) => new Field<Guid>.Present(id),
        Field<string>.Present => throw Malformed(name),
        Field<string>.Cleared => new Field<Guid>.Cleared(),
        _ => new Field<Guid>.Absent(),
    };

    private static ProblemException Malformed(string name) =>
        ProblemException.MalformedRequest("PATCH body field '" + name + "' has the wrong JSON type");

    public abstract record Field<T>
    {
        public sealed record Absent : Field<T>;

        public sealed record Cleared : Field<T>;

        public sealed record Present(T Value) : Field<T>;
    }
}
