using System.Data;
using Npgsql;
using Retrofit.Organization;
using Retrofit.Platform;
using IdField = Retrofit.Ticket.TicketChanges.Field<System.Guid>;
using StringField = Retrofit.Ticket.TicketChanges.Field<string>;

namespace Retrofit.Ticket;

/// The write side of tickets. Every command reads its caller once, refuses before writing anything, and answers with
/// the ticket as `TicketQueries` renders it. Each runs in one transaction at READ COMMITTED: a duplicate waiting on an
/// `Idempotency-Key` claim must see the owner's committed row, not fail serialization.
internal sealed class TicketCommands(
    NpgsqlDataSource dataSource,
    TicketRepository tickets,
    CallerLookup callers,
    TicketQueries queries,
    IdempotencyKeys idempotencyKeys,
    TimeProvider clock)
{
    private const int TitleMax = 200;
    private const int DescriptionMax = 10_000;
    private const int BodyMax = 10_000;
    private const int ResolutionMax = 2_000;

    // The TicketCategory vocabulary, which the ticket_category_check constraint also spells.
    private static readonly IReadOnlyList<string> Categories = Enum.GetNames<TicketCategory>();

    // The LinkType vocabulary, which the ticket_link_type_check constraint also spells.
    private static readonly IReadOnlyList<string> LinkTypes = Enum.GetNames<LinkType>();

    private static readonly IReadOnlyList<string> Priorities = Enum.GetNames<TicketPriority>();

    // CLOSED is reached only through close, which also records the closing time.
    private static readonly IReadOnlyList<string> EditableStatuses =
        Enum.GetValues<TicketStatus>().Where(status => status != TicketStatus.CLOSED).Select(status => status.ToString()).ToList();

    private delegate Task<T> Work<T>(NpgsqlConnection connection, NpgsqlTransaction transaction);

    /// Opens a ticket in the customer's organization: NEW, NORMAL, untriaged, version 0, with one CREATED entry.
    public Task<TicketDetails> Create(Guid callerId, string? title, string? description, string? category,
        string? idempotencyKey, CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            if (await callers.Current(callerId, ct) is not Caller.Customer customer)
            {
                throw TicketProblems.Forbidden();
            }

            var errors = new List<FieldError>();
            var trimmedTitle = ValidTitle(errors, title ?? "");
            var storedDescription = ValidDescription(errors, description ?? "");
            var storedCategory = category is null ? null : Validations.RequireAllowed(errors, "category", category, Categories);
            IdempotencyKeys.Validate(errors, idempotencyKey);
            Validations.ThrowIfInvalid(errors);

            var now = Now();
            if (idempotencyKey is not null)
            {
                var hash = idempotencyKeys.RequestHash("create-ticket", null, trimmedTitle, storedDescription, storedCategory);
                var replay = await idempotencyKeys.Claim(connection, transaction, callerId, idempotencyKey, hash, now, ct);
                if (replay is not null)
                {
                    return await Render(connection, transaction, customer, replay.Reference, ct);
                }
            }

            var id = Guid.NewGuid();
            var number = await tickets.Insert(connection, transaction, id, customer, trimmedTitle, storedDescription,
                storedCategory, now, ct);
            await tickets.Audit(connection, transaction, id, customer.Id, now,
                [new Ticket.Change(AuditedField.CREATED, null, trimmedTitle)], ct);
            if (idempotencyKey is not null)
            {
                await idempotencyKeys.Fill(connection, transaction, callerId, idempotencyKey, id, null,
                    StatusCodes.Status201Created, ct);
            }

            return await Render(connection, transaction, customer, new TicketReference(number).ToString(), ct);
        }, ct);

    /// Adds a public comment or, for support, an internal note, which may move the ticket on, see
    /// `Ticket.Commented`. The ticket row stays locked from the first read to the commit, so comments on one ticket
    /// serialize: each reads `now` after the lock, and the earliest support reply is the one `first_response_at`
    /// keeps. The lock comes before the key claim, and create never locks a ticket, so the two cannot deadlock.
    public Task<TicketDetails> AddComment(Guid callerId, string reference, string? body, bool? isInternal,
        string? idempotencyKey, CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var caller = await callers.Current(callerId, ct);
            var ticket = await queries.FindState(connection, transaction, caller, reference, true, ct)
                ?? throw TicketProblems.NotFound(reference);
            var now = Now();
            var note = isInternal == true;
            var fromSupport = caller is Caller.Support;
            if (note && !fromSupport)
            {
                throw TicketProblems.Forbidden();
            }

            var errors = new List<FieldError>();
            var storedBody = body ?? "";
            if (JavaText.IsBlank(storedBody))
            {
                errors.Add(new FieldError("body", "field.required", "Must not be blank."));
            }

            RequireAtMost(errors, "body", storedBody, BodyMax);
            RequireNoNul(errors, "body", storedBody);
            IdempotencyKeys.Validate(errors, idempotencyKey);
            Validations.ThrowIfInvalid(errors);

            if (idempotencyKey is not null)
            {
                var hash = idempotencyKeys.RequestHash("add-comment", ticket.Reference(), storedBody, note);
                var replay = await idempotencyKeys.Claim(connection, transaction, callerId, idempotencyKey, hash, now, ct);
                if (replay is not null)
                {
                    return await Render(connection, transaction, caller, replay.Reference, ct);
                }
            }

            if (!fromSupport && ticket.Status == TicketStatus.CLOSED)
            {
                throw TicketProblems.Closed(ticket.Reference());
            }

            var commented = ticket.Commented(fromSupport, note, now);
            // The row is locked, so its version cannot have moved since the read.
            if (!await tickets.Update(connection, transaction, ticket, commented, now, ct))
            {
                throw new InvalidOperationException("Ticket " + ticket.Reference() + " moved past its locked version");
            }

            var commentId = Guid.NewGuid();
            await tickets.InsertComment(connection, transaction, commentId, ticket.Id, caller.Id, note, storedBody, now, ct);
            await tickets.Audit(connection, transaction, ticket.Id, caller.Id, now, ticket.ChangesTo(commented), ct);
            if (idempotencyKey is not null)
            {
                await idempotencyKeys.Fill(connection, transaction, callerId, idempotencyKey, ticket.Id, commentId,
                    StatusCodes.Status201Created, ct);
            }

            return await Render(connection, transaction, caller, ticket.Reference(), ct);
        }, ct);

    /// Closes a ticket for its author from any status (withdrawing or confirming it) and for support staff once it is
    /// resolved. A close of a closed ticket that sends no other resolution changes nothing and answers the ticket as it
    /// is, whatever `If-Match`, so a retry after a lost response is no conflict (ADR 0003). There is no lock: of two
    /// closes based on one version only the first writes, see `Commit`. A blank resolution counts as absent and keeps
    /// the stored one.
    public Task<TicketDetails> Close(Guid callerId, string reference, string? resolution, string? ifMatch,
        CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var caller = await callers.Current(callerId, ct);
            var ticket = await queries.FindState(connection, transaction, caller, reference, false, ct)
                ?? throw TicketProblems.NotFound(reference);
            var closesOnlyResolved = !IsAuthor(caller, ticket);
            var now = Now();
            var errors = new List<FieldError>();
            var sentResolution = resolution is null || JavaText.IsBlank(resolution) ? null : resolution;
            if (sentResolution is not null)
            {
                RequireAtMost(errors, "resolution", sentResolution, ResolutionMax);
                RequireNoNul(errors, "resolution", sentResolution);
            }

            Validations.ThrowIfInvalid(errors);

            Ticket Closing(Ticket current) => current.Closed(sentResolution, now);
            if (Holds(ticket, Closing))
            {
                return await Render(connection, transaction, caller, ticket.Reference(), ct);
            }

            RequireCurrent(ifMatch, ticket);
            if (ticket.Status == TicketStatus.CLOSED)
            {
                throw TicketProblems.AlreadyClosed(ticket.Reference());
            }

            if (closesOnlyResolved && ticket.Status != TicketStatus.RESOLVED)
            {
                throw TicketProblems.NotResolved(ticket.Reference());
            }

            return await Commit(connection, transaction, caller, ticket, Closing, now, ct);
        }, ct);

    /// Applies a support edit as a merge patch. The body is validated in full before `If-Match` is looked at. An edit
    /// that changes nothing answers the ticket as it is, version and `updated_at` untouched, whatever `If-Match` and
    /// even on a closed ticket, so a retry after a lost response is no conflict (ADR 0003). An edit that changes
    /// something then needs a current `If-Match` and an open ticket, and only then meets the lifecycle rules, which
    /// depend on the ticket's status (see `RequireLifecycle`).
    public Task<TicketDetails> Update(Guid callerId, string reference, TicketChanges changes, string? ifMatch,
        CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var caller = await callers.Current(callerId, ct);
            var ticket = await queries.FindState(connection, transaction, caller, reference, false, ct)
                ?? throw TicketProblems.NotFound(reference);
            if (caller is not Caller.Support)
            {
                throw TicketProblems.Forbidden();
            }

            var errors = new List<FieldError>();
            var status = changes.Status is StringField.Present(var requested) && requested == nameof(TicketStatus.CLOSED)
                ? RefuseClosedStatus(errors, ticket.Status)
                : RequiredChoice(errors, "status", changes.Status, ticket.Status, EditableStatuses);
            var sentResolution = SentResolution(errors, changes.Resolution);
            var priority = RequiredChoice(errors, "priority", changes.Priority, ticket.Priority, Priorities);
            TicketCategory? category = changes.Category switch
            {
                StringField.Absent => ticket.Category,
                StringField.Cleared => null,
                StringField.Present(var value) =>
                    Validations.RequireAllowed(errors, "category", value, Categories) is { } known
                        ? Enum.Parse<TicketCategory>(known)
                        : ticket.Category,
                _ => throw new InvalidOperationException("Unknown field state."),
            };
            NamedRef? team = changes.TeamId switch
            {
                IdField.Absent => ticket.Team,
                IdField.Cleared => null,
                IdField.Present(var id) => await tickets.FindTeam(connection, transaction, id, ct)
                    ?? UnknownTeam(errors, ticket.Team),
                _ => throw new InvalidOperationException("Unknown field state."),
            };
            var teamChanged = team?.Id != ticket.Team?.Id;
            // The stored assignee is a member of the stored team (ticket_assignee_fk), so a new team never keeps them.
            NamedRef? assignee = changes.AssigneeId switch
            {
                IdField.Absent => teamChanged ? null : ticket.Assignee,
                IdField.Cleared => null,
                IdField.Present(var id) when !teamChanged && id == ticket.Assignee?.Id => ticket.Assignee,
                IdField.Present(var id) => await Assignable(connection, transaction, errors, id, team, ct),
                _ => throw new InvalidOperationException("Unknown field state."),
            };
            Validations.ThrowIfInvalid(errors);

            var resolution = sentResolution ?? ticket.Resolution;
            Ticket Editing(Ticket current) => current.WithFacts(status, resolution, priority, category, team, assignee);
            if (Holds(ticket, Editing))
            {
                return await Render(connection, transaction, caller, ticket.Reference(), ct);
            }

            RequireCurrent(ifMatch, ticket);
            if (ticket.Status == TicketStatus.CLOSED)
            {
                throw TicketProblems.Closed(ticket.Reference());
            }

            RequireLifecycle(ticket, status, changes.Resolution, sentResolution);
            return await Commit(connection, transaction, caller, ticket, Editing, Now(), ct);
        }, ct);

    /// Replaces a ticket's title or description, for its author while it is NEW and for support staff until it is
    /// closed (ADR 0004); an absent field keeps what is stored. The checks run in `Update`'s order: the caller, the
    /// fields, then an edit that changes nothing answers the ticket as it is whatever `If-Match` and the status, and
    /// only an edit that changes something needs a current `If-Match`, an open ticket and, for the author, a NEW one.
    public Task<TicketDetails> Edit(Guid callerId, string reference, TicketChanges.Field<string> title,
        TicketChanges.Field<string> description, string? ifMatch, CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var caller = await callers.Current(callerId, ct);
            var ticket = await queries.FindState(connection, transaction, caller, reference, false, ct)
                ?? throw TicketProblems.NotFound(reference);
            var editsOnlyNew = IsAuthor(caller, ticket);
            var errors = new List<FieldError>();
            var newTitle = title switch
            {
                StringField.Absent => ticket.Title,
                StringField.Cleared => RefuseNull(errors, "title", ticket.Title),
                StringField.Present(var value) => ValidTitle(errors, value),
                _ => throw new InvalidOperationException("Unknown field state."),
            };
            var newDescription = description switch
            {
                StringField.Absent => ticket.Description,
                StringField.Cleared => RefuseNull(errors, "description", ticket.Description),
                StringField.Present(var value) => ValidDescription(errors, value),
                _ => throw new InvalidOperationException("Unknown field state."),
            };
            Validations.ThrowIfInvalid(errors);

            Ticket Editing(Ticket current) => current.WithContent(newTitle, newDescription);
            if (Holds(ticket, Editing))
            {
                return await Render(connection, transaction, caller, ticket.Reference(), ct);
            }

            RequireCurrent(ifMatch, ticket);
            if (ticket.Status == TicketStatus.CLOSED)
            {
                throw TicketProblems.Closed(ticket.Reference());
            }

            if (editsOnlyNew && ticket.Status != TicketStatus.NEW)
            {
                throw TicketProblems.NotEditable(ticket.Reference());
            }

            return await Commit(connection, transaction, caller, ticket, Editing, Now(), ct);
        }, ct);

    /// Links two tickets as `type`, from either end, or switches the type of their link. Every write stores the pair
    /// from the later ticket to the earlier one, so a switch is one UPDATE that also rewrites the direction. The same
    /// type again answers the ticket as it is. Closed tickets are linked like open ones.
    public Task<TicketDetails> Link(Guid callerId, string reference, string linkedReference, string? type,
        CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var errors = new List<FieldError>();
            var known = Validations.RequireAllowed(errors, "type", type, LinkTypes);
            var pair = await LockPair(connection, transaction, callerId, reference, linkedReference, errors, ct);
            var requested = Enum.Parse<LinkType>(known!);
            var stored = pair.Stored;
            if (stored is not null && stored.Type == requested)
            {
                return await Render(connection, transaction, pair.Caller, pair.Addressed.Reference(), ct);
            }

            var later = pair.Later;
            var earlier = later == pair.Addressed ? pair.Other : pair.Addressed;
            if (stored is null)
            {
                var inserted = await tickets.InsertLink(connection, transaction, later.Id, earlier.Id, requested,
                    pair.Caller.Id, pair.Now, ct);
                // A safety net: every link writer holds both row locks, so no other insert can land in between.
                if (!inserted)
                {
                    return await Render(connection, transaction, pair.Caller, pair.Addressed.Reference(), ct);
                }
            }
            else
            {
                await tickets.UpdateLink(connection, transaction, stored.Id, requested, later.Id, earlier.Id, ct);
            }

            await RecordLinkChange(connection, transaction, pair, requested, ct);
            return await Render(connection, transaction, pair.Caller, pair.Addressed.Reference(), ct);
        }, ct);

    /// Removes the link between two tickets, from either end. When there is none, answers the ticket as it is.
    public Task<TicketDetails> Unlink(Guid callerId, string reference, string linkedReference,
        CancellationToken ct = default) =>
        InTransaction(async (connection, transaction) =>
        {
            var pair = await LockPair(connection, transaction, callerId, reference, linkedReference, [], ct);
            var stored = pair.Stored;
            if (stored is null)
            {
                return await Render(connection, transaction, pair.Caller, pair.Addressed.Reference(), ct);
            }

            await tickets.DeleteLink(connection, transaction, stored.Id, ct);
            await RecordLinkChange(connection, transaction, pair, null, ct);
            return await Render(connection, transaction, pair.Caller, pair.Addressed.Reference(), ct);
        }, ct);

    /// The standards' "a transaction per multi-row command": one connection and transaction at READ COMMITTED, rolled
    /// back by any refusal that escapes `work`.
    private async Task<T> InTransaction<T>(Work<T> work, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var result = await work(connection, transaction);
        await transaction.CommitAsync(ct);
        return result;
    }

    /// The current instant at the microsecond precision the database keeps, so the ticket a command writes equals the
    /// one read back.
    private DateTimeOffset Now()
    {
        var now = clock.GetUtcNow();
        return new DateTimeOffset(now.UtcTicks / 10 * 10, TimeSpan.Zero);
    }

    /// Whether `ticket` already holds what `change` asks for, so the command has nothing to write (ADR 0003).
    private static bool Holds(Ticket ticket, Func<Ticket, Ticket> change) => ticket.ChangesTo(change(ticket)).Count == 0;

    /// Writes `change` over `ticket` unless its version has moved on since the read, then records one history entry
    /// per changed field. When the version has moved on, a ticket that now holds what the change asks for is answered
    /// as it is: the same change from the same read committed first. Any other ticket is a conflict.
    private async Task<TicketDetails> Commit(NpgsqlConnection connection, NpgsqlTransaction transaction, Caller caller,
        Ticket ticket, Func<Ticket, Ticket> change, DateTimeOffset now, CancellationToken ct)
    {
        var changed = change(ticket);
        if (!await tickets.Update(connection, transaction, ticket, changed, now, ct))
        {
            var current = await queries.FindState(connection, transaction, caller, ticket.Reference(), false, ct)
                ?? throw TicketProblems.NotFound(ticket.Reference());
            if (Holds(current, change))
            {
                return await Render(connection, transaction, caller, ticket.Reference(), ct);
            }

            throw TicketProblems.Modified(current.Version);
        }

        await tickets.Audit(connection, transaction, ticket.Id, caller.Id, now, ticket.ChangesTo(changed), ct);
        return await Render(connection, transaction, caller, ticket.Reference(), ct);
    }

    /// The checks every link command makes before writing: the addressed ticket is visible, the caller is support
    /// staff, the other ticket is visible and is another ticket. `errors` holds the command's own field errors, so one
    /// 422 carries them all. Then locks the pair and reads its link.
    private async Task<LinkPair> LockPair(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid callerId,
        string reference, string linkedReference, List<FieldError> errors, CancellationToken ct)
    {
        var caller = await callers.Current(callerId, ct);
        var addressed = await queries.FindState(connection, transaction, caller, reference, false, ct)
            ?? throw TicketProblems.NotFound(reference);
        if (caller is not Caller.Support)
        {
            throw TicketProblems.Forbidden();
        }

        var other = await queries.FindState(connection, transaction, caller, linkedReference, false, ct)
            ?? throw TicketProblems.NotFound(linkedReference);
        RequireAnotherTicket(errors, addressed, other);
        Validations.ThrowIfInvalid(errors);

        await tickets.LockPair(connection, transaction, addressed.Id, other.Id, ct);
        var stored = await tickets.FindLink(connection, transaction, addressed.Id, other.Id, ct);
        var later = addressed.Number > other.Number ? addressed : other;
        return new LinkPair(caller, addressed, other, later, stored, Now());
    }

    /// Compared by id, so `ret-5` and `RET-5` are the same ticket.
    private static void RequireAnotherTicket(List<FieldError> errors, Ticket addressed, Ticket other)
    {
        if (addressed.Id == other.Id)
        {
            errors.Add(new FieldError("linkedReference", "linkedReference.self", "A ticket cannot be linked to itself."));
        }
    }

    /// Raises both tickets' version and updated time and writes one LINK entry on each, the addressed ticket first.
    /// The old value is read from the stored row; the new one from the later-to-earlier rule.
    private async Task RecordLinkChange(NpgsqlConnection connection, NpgsqlTransaction transaction, LinkPair pair,
        LinkType? after, CancellationToken ct)
    {
        var addressed = pair.Addressed;
        var other = pair.Other;
        await tickets.TouchPair(connection, transaction, addressed.Id, other.Id, pair.Now, ct);
        var before = pair.Stored;
        foreach (var ticket in new[] { addressed, other })
        {
            var otherTicket = ticket == addressed ? other : addressed;
            await tickets.Audit(connection, transaction, ticket.Id, pair.Caller.Id, pair.Now,
                [new Ticket.Change(AuditedField.LINK,
                    before is null ? null : SideValue(before.Type, before.TicketId, ticket, otherTicket),
                    after is null ? null : SideValue(after.Value, pair.Later.Id, ticket, otherTicket))], ct);
        }
    }

    /// A link as `ticket` reads it, as `TicketQueries` names the relation: `RELATED RET-1003`,
    /// `POTENTIAL_DUPLICATE_OF RET-1001` on the ticket it is stored from, `HAS_POTENTIAL_DUPLICATE RET-1022` on the
    /// other one.
    private static string SideValue(LinkType type, Guid storedFrom, Ticket ticket, Ticket otherTicket)
    {
        var relation = type switch
        {
            LinkType.RELATED => LinkRelation.RELATED,
            LinkType.POTENTIAL_DUPLICATE => storedFrom == ticket.Id
                ? LinkRelation.POTENTIAL_DUPLICATE_OF
                : LinkRelation.HAS_POTENTIAL_DUPLICATE,
            _ => throw new InvalidOperationException($"Unknown link type {type}."),
        };
        return relation + " " + otherTicket.Reference();
    }

    /// Whether the caller acts as the ticket's author rather than as support staff; any other customer is forbidden.
    private static bool IsAuthor(Caller caller, Ticket ticket) => caller switch
    {
        Caller.Customer customer when customer.Id != ticket.AuthorId => throw TicketProblems.Forbidden(),
        Caller.Customer => true,
        _ => false,
    };

    /// The resolution an edit sends, checked on its own: a blank one counts as absent, `null` is `field.required`.
    private static string? SentResolution(List<FieldError> errors, StringField change)
    {
        string? sent;
        switch (change)
        {
            case StringField.Cleared:
                errors.Add(new FieldError("resolution", "field.required", "Must not be null."));
                sent = null;
                break;
            case StringField.Present(var value):
                sent = JavaText.IsBlank(value) ? null : value;
                break;
            default:
                sent = null;
                break;
        }

        if (sent is not null)
        {
            RequireAtMost(errors, "resolution", sent, ResolutionMax);
            RequireNoNul(errors, "resolution", sent);
        }

        return sent;
    }

    /// The rules that depend on the ticket's current status, checked only once `If-Match` has shown the caller read
    /// that status, so a stale edit answers 412 rather than a 422 about a status the caller never saw. The status
    /// moves only as `CanMoveTo` allows, a sent resolution needs a resulting status of RESOLVED, and moving to
    /// RESOLVED needs one sent or stored.
    private static void RequireLifecycle(Ticket ticket, TicketStatus status, StringField change, string? sentResolution)
    {
        var errors = new List<FieldError>();
        if (status != ticket.Status && !ticket.Status.CanMoveTo(status))
        {
            errors.Add(new FieldError("status", "status.not-allowed", "Cannot move from " + ticket.Status + " to " + status + "."));
        }

        if (sentResolution is not null && status != TicketStatus.RESOLVED)
        {
            errors.Add(new FieldError("resolution", "resolution.not-resolved", "Only a resolved ticket takes a resolution."));
        }

        if (sentResolution is null && status == TicketStatus.RESOLVED && ticket.Status != TicketStatus.RESOLVED
            && ticket.Resolution is null && change is not StringField.Cleared)
        {
            errors.Add(new FieldError("resolution", "field.required", "Resolving needs a resolution."));
        }

        Validations.ThrowIfInvalid(errors);
    }

    /// The title as stored, trimmed: one rule for raising and editing a ticket.
    private static string ValidTitle(List<FieldError> errors, string title)
    {
        var trimmed = JavaText.Strip(title);
        if (trimmed.Length == 0)
        {
            errors.Add(new FieldError("title", "field.required", "Must not be blank."));
        }

        RequireAtMost(errors, "title", trimmed, TitleMax);
        RequireNoNul(errors, "title", trimmed);
        return trimmed;
    }

    /// The description as stored, as sent and possibly empty: one rule for raising and editing a ticket.
    private static string ValidDescription(List<FieldError> errors, string description)
    {
        RequireAtMost(errors, "description", description, DescriptionMax);
        RequireNoNul(errors, "description", description);
        return description;
    }

    /// The stored value for a field that cannot be cleared, which an edit leaves out instead to keep it.
    private static string RefuseNull(List<FieldError> errors, string field, string stored)
    {
        errors.Add(new FieldError(field, "field.required", "Must not be null."));
        return stored;
    }

    private static TicketStatus RefuseClosedStatus(List<FieldError> errors, TicketStatus stored)
    {
        errors.Add(new FieldError("status", "status.closed", "Close the ticket to set it to CLOSED."));
        return stored;
    }

    private static NamedRef? UnknownTeam(List<FieldError> errors, NamedRef? stored)
    {
        errors.Add(new FieldError("teamId", "teamId.unknown", "No such team."));
        return stored;
    }

    /// A field that cannot be cleared: absent keeps `stored`, `null` is `field.required`, a value must be allowed.
    private static E RequiredChoice<E>(List<FieldError> errors, string field, StringField change, E stored,
        IReadOnlyList<string> allowed)
        where E : struct, Enum
    {
        switch (change)
        {
            case StringField.Cleared:
                errors.Add(new FieldError(field, "field.required", "Must not be null."));
                return stored;
            case StringField.Present(var value):
                var known = Validations.RequireAllowed(errors, field, value, allowed);
                return known is null ? stored : Enum.Parse<E>(known);
            default:
                return stored;
        }
    }

    /// The newly chosen assignee: a support account (`assigneeId.unknown` otherwise) that is enabled and a member of
    /// the resulting team (`assigneeId.not-in-team` otherwise).
    private async Task<NamedRef?> Assignable(NpgsqlConnection connection, NpgsqlTransaction transaction,
        List<FieldError> errors, Guid assigneeId, NamedRef? team, CancellationToken ct)
    {
        var account = await tickets.FindSupportAccount(connection, transaction, assigneeId, ct);
        if (account is null)
        {
            errors.Add(new FieldError("assigneeId", "assigneeId.unknown", "No such support account."));
            return null;
        }

        if (!account.Enabled || team is null || team.Id != account.TeamId)
        {
            errors.Add(new FieldError("assigneeId", "assigneeId.not-in-team", "Must be an enabled member of the ticket's team."));
            return null;
        }

        return account.Ref;
    }

    /// The `If-Match` step shared by the conditional writes: 428 without one, 412 unless it names the current version.
    private static void RequireCurrent(string? ifMatch, Ticket ticket)
    {
        if (ifMatch is null)
        {
            throw TicketProblems.PreconditionRequired();
        }

        if (!EntityTags.Matches(ifMatch, ticket.Version))
        {
            throw TicketProblems.Modified(ticket.Version);
        }
    }

    private async Task<TicketDetails> Render(NpgsqlConnection connection, NpgsqlTransaction transaction, Caller caller,
        string reference, CancellationToken ct) =>
        await queries.Find(connection, transaction, caller, reference, ct) ?? throw TicketProblems.NotFound(reference);

    /// Counts characters, not UTF-16 units, so a limit means the same for every script.
    private static void RequireAtMost(List<FieldError> errors, string field, string value, int max)
    {
        if (JavaText.CodePointLength(value) > max)
        {
            errors.Add(new FieldError(field, "field.too-long", "Must be at most " + max + " characters."));
        }
    }

    /// Postgres text cannot hold U+0000, so it is refused here rather than failing the write.
    private static void RequireNoNul(List<FieldError> errors, string field, string value)
    {
        if (value.Contains('\u0000'))
        {
            errors.Add(new FieldError(field, "field.invalid", "Must not contain the NUL character."));
        }
    }

    /// Two tickets a link command addresses, locked, with the link stored between them and the ticket that is later.
    private sealed record LinkPair(Caller Caller, Ticket Addressed, Ticket Other, Ticket Later,
        TicketRepository.StoredLink? Stored, DateTimeOffset Now);
}
