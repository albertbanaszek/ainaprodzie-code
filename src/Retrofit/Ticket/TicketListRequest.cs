using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Retrofit.Platform;

namespace Retrofit.Ticket;

/// The order and the window of a ticket list. A page and size out of range is a validation problem (422) for every
/// caller, the API's included.
internal sealed record TicketPageRequest
{
    public const int MaxSize = 100;

    public TicketPageRequest(TicketSort sort, int page, int size)
    {
        var errors = new List<FieldError>();
        Validate(errors, page, size);
        Validations.ThrowIfInvalid(errors);
        Sort = sort;
        Page = page;
        Size = size;
    }

    public TicketSort Sort { get; }

    public int Page { get; }

    public int Size { get; }

    /// The constructor's checks without throwing, so a caller can report them with the filter's in one problem.
    public static void Validate(List<FieldError> errors, int page, int size)
    {
        if (page < 0)
        {
            errors.Add(new FieldError("page", "page.invalid", "Must be 0 or more."));
        }

        if (size < 1 || size > MaxSize)
        {
            errors.Add(new FieldError("size", "size.invalid", "Must be between 1 and " + MaxSize + "."));
        }
    }
}

/// Reads the query of `GET /api/tickets` the way Spring's conversion service read it, from the raw query string:
/// parameter names match exactly (not ignoring case), a repeated single-valued parameter is its values joined by
/// commas, a set is a comma-separated list or a repeated key, and a blank value is no value (the parameter's default
/// when it has one). A value that cannot be converted is a 400 naming the first parameter, in the order the
/// controller declared them; the page, size and instants that were read are then checked together, so one 422 lists
/// every field.
internal sealed partial class TicketListRequest
{
    private const string DefaultSort = nameof(TicketSort.RECENTLY_UPDATED);

    private readonly List<(string Name, string Value)> pairs;

    private TicketListRequest(HttpRequest request)
    {
        pairs = [];
        foreach (var pair in new QueryStringEnumerable(request.QueryString.Value))
        {
            pairs.Add((pair.DecodeName().ToString(), pair.DecodeValue().ToString()));
        }
    }

    public static (TicketFilter Filter, TicketPageRequest Page) Bind(HttpRequest request)
    {
        var query = new TicketListRequest(request);
        var text = query.Single("text");
        var organizationId = query.Uuid("organizationId");
        var statuses = query.Constants<TicketStatus>("status");
        var categories = query.Constants<TicketCategory>("category");
        var priorities = query.Constants<TicketPriority>("priority");
        var teamId = query.Uuid("teamId");
        var assigneeId = query.Uuid("assigneeId");
        var slaBreached = query.Flag("slaBreached");
        var authorId = query.Uuid("authorId");
        var (createdFrom, createdFromOutOfRange) = query.Instant("createdFrom");
        var (createdTo, createdToOutOfRange) = query.Instant("createdTo");
        var (deadlineBefore, deadlineBeforeOutOfRange) = query.Instant("deadlineBefore");
        var attention = query.Constant<Attention>("attention");
        var sort = query.Constant<TicketSort>("sort", DefaultSort) ?? TicketSort.RECENTLY_UPDATED;
        var page = query.Int("page", 0);
        var size = query.Int("size", 20);

        var errors = new List<FieldError>();
        TicketPageRequest.Validate(errors, page, size);
        TicketFilter.Validate(errors, createdFrom, createdTo, deadlineBefore,
            createdFromOutOfRange, createdToOutOfRange, deadlineBeforeOutOfRange);
        Validations.ThrowIfInvalid(errors);
        return (
            new TicketFilter(text, organizationId, statuses, categories, priorities, teamId, assigneeId, slaBreached,
                authorId, createdFrom, createdTo, deadlineBefore, attention),
            new TicketPageRequest(sort, page, size));
    }

    private static ProblemException Unreadable(string name) =>
        ProblemException.MalformedRequest($"The request parameter '{name}' could not be read.");

    private List<string> Values(string name) => [.. pairs.Where(pair => pair.Name == name).Select(pair => pair.Value)];

    /// Null when the parameter is absent; repeated keys are joined by commas, as Spring hands several values to a
    /// parameter that is not a collection.
    private string? Single(string name)
    {
        var values = Values(name);
        return values.Count == 0 ? null : string.Join(',', values);
    }

    /// A value Spring converts to null: an empty or whitespace-only one.
    private string? Present(string name)
    {
        var value = Single(name);
        return value is null || JavaText.IsBlank(value) ? null : JavaText.Strip(value);
    }

    private Guid? Uuid(string name)
    {
        var value = Present(name);
        if (value is null)
        {
            return null;
        }

        return Guid.TryParseExact(value, "D", out var id) ? id : throw Unreadable(name);
    }

    /// `true`, `on`, `yes` and `1`, or `false`, `off`, `no` and `0`, in any case.
    private bool? Flag(string name)
    {
        var value = Present(name);
        return value?.ToLowerInvariant() switch
        {
            null => null,
            "true" or "on" or "yes" or "1" => true,
            "false" or "off" or "no" or "0" => false,
            _ => throw Unreadable(name),
        };
    }

    private (DateTimeOffset? Value, bool OutOfRange) Instant(string name)
    {
        var value = Single(name);
        if (value is null || JavaText.IsBlank(value))
        {
            return (null, false);
        }

        return InstantConverter.TryParse(value, out var instant, out var outOfRange)
            ? (outOfRange ? null : instant, outOfRange)
            : throw Unreadable(name);
    }

    /// The enum constant of that exact name (not ignoring case); a blank value is `fallback`, or null when there is none.
    private T? Constant<T>(string name, string? fallback = null)
        where T : struct, System.Enum
    {
        var value = Present(name) ?? fallback;
        return value is null ? null : ParseConstant<T>(name, value);
    }

    /// One comma-separated value, or one element per repeated key (a list inside a repeated key is not split). A blank
    /// element narrows nothing.
    private IReadOnlyList<T> Constants<T>(string name)
        where T : struct, System.Enum
    {
        var values = Values(name);
        var elements = values.Count == 1 ? values[0].Split(',') : values.ToArray();
        return [.. elements.Select(JavaText.Strip).Where(element => element.Length > 0).Select(element => ParseConstant<T>(name, element))];
    }

    private static T ParseConstant<T>(string name, string value)
        where T : struct, System.Enum =>
        Array.Exists(System.Enum.GetNames<T>(), constant => constant == value)
            ? System.Enum.Parse<T>(value)
            : throw Unreadable(name);

    /// A number as Spring's `NumberUtils.parseNumber` reads an `int`: whitespace anywhere is dropped, and a `-0x` or
    /// `#` prefix reads hexadecimal. An empty value is the default; a number outside `int` is unreadable.
    private int Int(string name, int fallback)
    {
        var value = Single(name);
        if (string.IsNullOrEmpty(value))
        {
            return fallback;
        }

        var digits = Whitespace().Replace(value, "");
        var negative = digits.StartsWith('-');
        var unsigned = negative ? digits[1..] : digits;
        long parsed;
        if (HexPrefix().IsMatch(unsigned))
        {
            var hex = unsigned.StartsWith('#') ? unsigned[1..] : unsigned[2..];
            if (!long.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed))
            {
                throw Unreadable(name);
            }

            parsed = negative ? -parsed : parsed;
        }
        else if (!long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
        {
            throw Unreadable(name);
        }

        return parsed is >= int.MinValue and <= int.MaxValue ? (int)parsed : throw Unreadable(name);
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\A(0[xX]|#)", RegexOptions.CultureInvariant)]
    private static partial Regex HexPrefix();
}
