using Dapper;
using Retrofit.Organization;
using Retrofit.Platform;
using Retrofit.Ticket;

namespace Retrofit.Tests.Ticket;

/// `TicketQueries` against the real schema: visibility, the SLA, the filters, the sorts, the counts and the details.
[Collection("retrofit")]
public class TicketQueriesTests(RetrofitFactory factory)
{
    private readonly TicketQueries _queries = new(factory.DataSource, new CallerLookup(factory.DataSource), TimeProvider.System);
    private readonly CallerLookup _callers = new(factory.DataSource);
    private readonly TicketFixtures _fixtures = new(factory.DataSource);

    [Fact]
    public async Task CustomerListsOnlyTheirOrganizationsTickets()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var colleague = await _fixtures.Customer(organization);
        var outsider = await _fixtures.Customer(await _fixtures.Organization());
        var own = await _fixtures.Ticket(customer).Insert();
        var colleagues = await _fixtures.Ticket(colleague).Insert();
        await _fixtures.Ticket(outsider).Insert();

        var page = await _queries.List(customer, new FilterBuilder().Build(), FirstPage(50));

        SameItems([own.Reference, colleagues.Reference], page.Items.Select(item => item.Reference));
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task SupportListsEveryOrganizationsTicketsAndCanNarrowToOne()
    {
        var support = await _fixtures.Support(await _fixtures.Team());
        var acme = await _fixtures.Organization();
        var globex = await _fixtures.Organization();
        // A title no other ticket has, so the list holds both however many tickets the shared database holds.
        var title = "Shared export " + Guid.NewGuid();
        var acmeTicket = await _fixtures.Ticket(await _fixtures.Customer(acme)).Title(title).Insert();
        var globexTicket = await _fixtures.Ticket(await _fixtures.Customer(globex)).Title(title).Insert();

        var everything = await _queries.List(support, new FilterBuilder().WithText(title).Build(), FirstPage(100));
        var onlyAcme = await _queries.List(support, new FilterBuilder().WithOrganization(acme).Build(), FirstPage(100));

        SameItems([acmeTicket.Reference, globexTicket.Reference], everything.Items.Select(item => item.Reference));
        Assert.Equal([acmeTicket.Reference], onlyAcme.Items.Select(item => item.Reference));
    }

    [Fact]
    public async Task StateOfAnotherOrganizationsTicketIsNotFoundForACustomer()
    {
        var customer = await _callers.Current(await _fixtures.Customer(await _fixtures.Organization()));
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        Assert.Null(await FindState(customer, foreign.Reference, true));
    }

    [Fact]
    public async Task StateOfAVisibleTicketCarriesTheFactsAWriteDecidesOn()
    {
        var team = await _fixtures.Team();
        var assignee = await _fixtures.Support(team);
        var author = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(author).Title("Charged twice").Description("Two invoices for March.")
            .Status("RESOLVED").Priority("HIGH").Category("BUG").Team(team).Assignee(assignee).Resolution("Refunded.")
            .Insert();
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE ticket SET version = 3 WHERE id = @id", new { id = ticket.Id });
        var teamName = await connection.ExecuteScalarAsync<string>("SELECT name FROM team WHERE id = @id", new { id = team });
        var assigneeName = await connection.ExecuteScalarAsync<string>(
            "SELECT display_name FROM app_user WHERE id = @id", new { id = assignee });
        var expected = new Retrofit.Ticket.Ticket(ticket.Id, long.Parse(ticket.Reference["RET-".Length..]), 3, author,
            "Charged twice", "Two invoices for March.", TicketStatus.RESOLVED, TicketPriority.HIGH, TicketCategory.BUG,
            new NamedRef(team, teamName!), new NamedRef(assignee, assigneeName!), "Refunded.", null, null);

        var asAuthor = await FindState(await _callers.Current(author), ticket.Reference, false);
        var lockedForSupport = await FindState(await _callers.Current(assignee), ticket.Reference, true);

        Assert.Equal(expected, asAuthor);
        Assert.Equal(expected, lockedForSupport);
    }
    [Fact]
    public async Task CustomerCannotOpenAnotherOrganizationsTicket()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();

        Assert.Null(await _queries.Find(await _callers.Current(customer), foreign.Reference));
    }

    [Fact]
    public async Task ReferenceIsMatchedCaseInsensitivelyAndAnythingElseFindsNothing()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        var caller = await _callers.Current(customer);

        Assert.NotNull(await _queries.Find(caller, " " + ticket.Reference.ToLowerInvariant() + " "));
        Assert.Null(await _queries.Find(caller, ticket.Reference["RET-".Length..]));
        Assert.Null(await _queries.Find(caller, "RET-"));
        Assert.Null(await _queries.Find(caller, "RET-99999999999999999999"));
    }

    [Fact]
    public async Task CustomerReadsThePublicConversationWithoutInternalNotes()
    {
        var team = await _fixtures.Team();
        var support = await _fixtures.Support(team);
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Status("IN_PROGRESS").Team(team).CreatedAgo(TimeSpan.FromHours(5))
            .AnsweredAfter(TimeSpan.FromHours(1)).Insert();
        var created = ticket.CreatedAt;
        await _fixtures.Comment(ticket.Id, support, false, "Could you send a screenshot?", created + TimeSpan.FromHours(1));
        await _fixtures.Comment(ticket.Id, support, true, "Customer is on the churn list.", created + TimeSpan.FromHours(2));
        await _fixtures.Comment(ticket.Id, customer, false, "Attached.", created + TimeSpan.FromHours(3));

        var asCustomer = (await Find(customer, ticket.Reference))!;
        var asSupport = (await Find(support, ticket.Reference))!;

        Assert.Equal(["Could you send a screenshot?", "Attached."], asCustomer.Comments.Select(comment => comment.Body));
        Assert.Equal(
            [("Could you send a screenshot?", false), ("Customer is on the churn list.", true), ("Attached.", false)],
            asSupport.Comments.Select(comment => (comment.Body, comment.Internal)));
        Assert.Equal([true, true, false], asSupport.Comments.Select(comment => comment.FromSupport));
    }

    [Fact]
    public async Task UnansweredTicketKeepsWaitingAndIsBreachedOncePastItsDeadline()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        var overdue = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        var fresh = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();

        var overdueSla = (await Summary(customer, overdue)).Sla;
        var freshSla = (await Summary(customer, fresh)).Sla;

        Assert.Equal(overdue.CreatedAt + TimeSpan.FromHours(4), overdueSla.ResponseDeadline);
        Assert.InRange(overdueSla.WaitingTime, TimeSpan.FromHours(5), TimeSpan.FromHours(5) + TimeSpan.FromMinutes(1));
        Assert.True(overdueSla.Breached);
        Assert.Equal(fresh.CreatedAt + TimeSpan.FromHours(4), freshSla.ResponseDeadline);
        Assert.InRange(freshSla.WaitingTime, TimeSpan.FromHours(1), TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        Assert.False(freshSla.Breached);
    }

    [Fact]
    public async Task AnsweredTicketStopsWaitingAtItsFirstResponse()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        var late = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(2))
            .AnsweredAfter(TimeSpan.FromHours(6)).Insert();
        var onTime = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(2))
            .AnsweredAfter(TimeSpan.FromHours(4)).Insert();

        var lateSla = (await Summary(customer, late)).Sla;
        var onTimeSla = (await Summary(customer, onTime)).Sla;

        Assert.Equal(TimeSpan.FromHours(6), lateSla.WaitingTime);
        Assert.True(lateSla.Breached);
        Assert.Equal(TimeSpan.FromHours(4), onTimeSla.WaitingTime);
        Assert.False(onTimeSla.Breached, "an answer exactly at the deadline is in time");
    }

    [Fact]
    public async Task TicketClosedWithoutAnyResponseStopsWaitingAtItsClosing()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        var closedInTime = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromDays(2)).ClosedAfter(TimeSpan.FromHours(1))
            .Insert();
        var closedLate = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromDays(2)).ClosedAfter(TimeSpan.FromHours(5))
            .Insert();

        var inTimeSla = (await Summary(customer, closedInTime)).Sla;
        var lateSla = (await Summary(customer, closedLate)).Sla;

        Assert.Equal(TimeSpan.FromHours(1), inTimeSla.WaitingTime);
        Assert.False(inTimeSla.Breached);
        Assert.Equal(TimeSpan.FromHours(5), lateSla.WaitingTime);
        Assert.True(lateSla.Breached, "closing does not undo a deadline already missed");
        Assert.Equal(closedLate.CreatedAt + TimeSpan.FromHours(5), (await Summary(customer, closedLate)).ClosedAt);
    }

    [Fact]
    public async Task UnansweredCustomerCommentIsTheLatestPublicCommentByACustomerOnATicketInProgressAfterItsFirstResponse()
    {
        var support = await _fixtures.Support(await _fixtures.Team());
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var answeredBack = await Conversation(support, customer, "IN_PROGRESS", true, "customer", "support");
        var awaitingSupport = await Conversation(support, customer, "IN_PROGRESS", true, "support", "customer");
        var onlyANoteSince = await Conversation(support, customer, "IN_PROGRESS", true, "support", "customer", "note");
        var setToWaitingForCustomer = await Conversation(support, customer, "WAITING_FOR_CUSTOMER", true, "support", "customer");
        var resolved = await Conversation(support, customer, "RESOLVED", true, "support", "customer");
        var beforeTheFirstResponse = await Conversation(support, customer, "NEW", false, "customer");

        Assert.Equal(awaitingSupport.LastPublicAt, (await Summary(support, awaitingSupport.Ticket)).UnansweredCustomerCommentAt);
        Assert.Equal(awaitingSupport.LastPublicAt, (await Summary(customer, awaitingSupport.Ticket)).UnansweredCustomerCommentAt);
        Assert.Equal(onlyANoteSince.LastPublicAt, (await Summary(support, onlyANoteSince.Ticket)).UnansweredCustomerCommentAt);
        foreach (var conversation in new[] { answeredBack, setToWaitingForCustomer, resolved, beforeTheFirstResponse })
        {
            Assert.Null((await Summary(support, conversation.Ticket)).UnansweredCustomerCommentAt);
        }
    }

    [Fact]
    public async Task AttentionFilterKeepsWhatEachDeskCountHoldsWithinWhatTheCallerMaySee()
    {
        var team = await _fixtures.Team();
        var support = await _fixtures.Support(team);
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var pastDeadline = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Team(team).Assignee(support).Insert();
        var dueWithinHour = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromMinutes(210)).Team(team)
            .Assignee(support).Insert();
        var unassigned = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(1))
            .AnsweredAfter(TimeSpan.FromHours(1)).Insert();
        var awaitingSupport = (await Conversation(support, customer, "IN_PROGRESS", true, "support", "customer")).Ticket;
        var foreign = (await Conversation(support, await _fixtures.Customer(await _fixtures.Organization()), "IN_PROGRESS",
            true, "support", "customer")).Ticket;

        Assert.Equal([pastDeadline.Reference], await References(support, InOrganization(organization).WithAttention(Attention.PAST_DEADLINE)));
        Assert.Equal([dueWithinHour.Reference], await References(support, InOrganization(organization).WithAttention(Attention.DUE_WITHIN_HOUR)));
        SameItems([unassigned.Reference, awaitingSupport.Reference],
            await References(support, InOrganization(organization).WithAttention(Attention.UNASSIGNED)));
        Assert.Equal([awaitingSupport.Reference],
            await References(support, InOrganization(organization).WithAttention(Attention.UNANSWERED_CUSTOMER_COMMENT)));
        var asCustomer = await References(customer, new FilterBuilder().WithAttention(Attention.UNANSWERED_CUSTOMER_COMMENT));
        Assert.Equal([awaitingSupport.Reference], asCustomer);
        Assert.DoesNotContain(foreign.Reference, asCustomer);
    }

    [Fact]
    public async Task EachAttentionFilterHoldsAsManyTicketsAsItsDeskCount()
    {
        var team = await _fixtures.Team();
        var support = await _fixtures.Support(team);
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromMinutes(210)).Insert();
        await Conversation(support, customer, "IN_PROGRESS", true, "support", "customer");

        var counts = await _queries.Counts(support);

        Assert.Equal(counts.PastDeadline, await Total(support, Attention.PAST_DEADLINE));
        Assert.Equal(counts.DueWithinHour, await Total(support, Attention.DUE_WITHIN_HOUR));
        Assert.Equal(counts.Unassigned, await Total(support, Attention.UNASSIGNED));
        Assert.Equal(counts.UnansweredCustomerComment, await Total(support, Attention.UNANSWERED_CUSTOMER_COMMENT));
    }

    [Fact]
    public async Task CustomerSeesOnlyLinksToTicketsTheyMaySee()
    {
        var support = await _fixtures.Support(await _fixtures.Team());
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        var related = await _fixtures.Ticket(customer).Title("Same problem last week").Insert();
        var foreignOriginal = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();
        await _fixtures.Link(related.Id, ticket.Id, "RELATED", support);
        await _fixtures.Link(ticket.Id, foreignOriginal.Id, "POTENTIAL_DUPLICATE", support);

        var asCustomer = (await Find(customer, ticket.Reference))!;
        var asSupport = (await Find(support, ticket.Reference))!;
        var originalAsSupport = (await Find(support, foreignOriginal.Reference))!;

        Assert.Equal([(LinkRelation.RELATED, related.Reference, "Same problem last week")],
            asCustomer.Links.Select(link => (link.Relation, link.Reference, link.Title)));
        Assert.Equal(
            new[] { (LinkRelation.RELATED, related.Reference), (LinkRelation.POTENTIAL_DUPLICATE_OF, foreignOriginal.Reference) }
                .OrderBy(link => link.Item2, StringComparer.Ordinal),
            asSupport.Links.Select(link => (link.Relation, link.Reference)).OrderBy(link => link.Reference, StringComparer.Ordinal));
        Assert.Equal([(LinkRelation.HAS_POTENTIAL_DUPLICATE, ticket.Reference)],
            originalAsSupport.Links.Select(link => (link.Relation, link.Reference)));
    }

    [Fact]
    public async Task CustomerHistoryLeavesOutLinksToTicketsTheyMayNotSee()
    {
        var support = await _fixtures.Support(await _fixtures.Team());
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        var related = await _fixtures.Ticket(customer).Insert();
        var foreign = await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).Insert();
        var now = DateTimeOffset.UtcNow;
        await _fixtures.Audit(ticket.Id, support, now.AddSeconds(-60), "LINK", null, "RELATED " + related.Reference);
        await _fixtures.Audit(ticket.Id, support, now, "LINK", null, "POTENTIAL_DUPLICATE " + foreign.Reference);

        var asCustomer = (await Find(customer, ticket.Reference))!.History;
        var asSupport = (await Find(support, ticket.Reference))!.History;

        Assert.Equal(["RELATED " + related.Reference], asCustomer.Select(entry => entry.NewValue));
        Assert.Equal(["RELATED " + related.Reference, "POTENTIAL_DUPLICATE " + foreign.Reference],
            asSupport.Select(entry => entry.NewValue));
    }

    [Fact]
    public async Task HistoryListsEveryChangeInTheOrderItHappened()
    {
        var team = await _fixtures.Team();
        var support = await _fixtures.Support(team);
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Status("RESOLVED").Team(team).CreatedAgo(TimeSpan.FromDays(1)).Insert();
        var triagedAt = ticket.CreatedAt + TimeSpan.FromHours(1);
        await _fixtures.Audit(ticket.Id, support, triagedAt.AddSeconds(60), "STATUS", "NEW", "IN_PROGRESS");
        await _fixtures.Audit(ticket.Id, support, triagedAt, "TEAM", null, "Identity");
        await _fixtures.Audit(ticket.Id, support, triagedAt + TimeSpan.FromHours(2), "STATUS", "IN_PROGRESS", "RESOLVED");

        var history = (await Find(customer, ticket.Reference))!.History;

        Assert.Equal(
            [(AuditedField.TEAM, null, "Identity"), (AuditedField.STATUS, "NEW", "IN_PROGRESS"),
                (AuditedField.STATUS, "IN_PROGRESS", "RESOLVED")],
            history.Select(entry => (entry.Field, entry.OldValue, entry.NewValue)));
        Assert.Equal(triagedAt, history[0].ChangedAt);
        Assert.All(history, entry => Assert.Equal(support, entry.Actor.Id));
    }

    [Fact]
    public async Task EachFilterNarrowsTheListAndFiltersCombine()
    {
        var identity = await _fixtures.Team();
        var ivy = await _fixtures.Support(identity);
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var untriaged = await _fixtures.Ticket(customer).Insert();
        var bug = await _fixtures.Ticket(customer).Status("IN_PROGRESS").Category("BUG").Priority("HIGH").Team(identity)
            .Assignee(ivy).AnsweredAfter(TimeSpan.FromMinutes(10)).Insert();
        var question = await _fixtures.Ticket(customer).Status("WAITING_FOR_CUSTOMER").Category("QUESTION").Team(identity)
            .AnsweredAfter(TimeSpan.FromMinutes(10)).Insert();

        SameItems([untriaged.Reference, bug.Reference],
            await References(ivy, InOrganization(organization).WithStatuses(TicketStatus.NEW, TicketStatus.IN_PROGRESS)));
        Assert.Equal([question.Reference], await References(ivy, InOrganization(organization).WithCategories(TicketCategory.QUESTION)));
        Assert.Equal([bug.Reference], await References(ivy, InOrganization(organization).WithPriorities(TicketPriority.HIGH)));
        SameItems([bug.Reference, question.Reference], await References(ivy, InOrganization(organization).WithTeam(identity)));
        Assert.Equal([bug.Reference], await References(ivy, InOrganization(organization).WithAssignee(ivy)));
        Assert.Empty(await References(ivy, InOrganization(organization).WithTeam(identity).WithStatuses(TicketStatus.NEW)));
    }

    [Fact]
    public async Task AuthorFilterKeepsTheTicketsTheCustomerRaisedAndNeverReachesAnotherOrganization()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var colleague = await _fixtures.Customer(organization);
        var outsider = await _fixtures.Customer(await _fixtures.Organization());
        var support = await _fixtures.Support(await _fixtures.Team());
        var raised = await _fixtures.Ticket(customer).Insert();
        await _fixtures.Ticket(colleague).Insert();
        var outsiders = await _fixtures.Ticket(outsider).Insert();

        Assert.Equal([raised.Reference], await References(customer, new FilterBuilder().WithAuthor(customer)));
        Assert.Empty(await References(customer, new FilterBuilder().WithAuthor(outsider)));
        Assert.Equal([outsiders.Reference], await References(support, new FilterBuilder().WithAuthor(outsider)));
    }

    [Fact]
    public async Task CreationRangeIncludesItsStartAndExcludesItsEndSoConsecutiveRangesNeverOverlap()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var threeHoursOld = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(3)).Insert();
        var twoHoursOld = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(2)).Insert();
        var oneHourOld = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization())).CreatedAgo(TimeSpan.FromHours(2)).Insert();
        var from = twoHoursOld.CreatedAt;

        SameItems([twoHoursOld.Reference, oneHourOld.Reference], await References(customer, new FilterBuilder().WithCreatedFrom(from)),
            "another organization's ticket in the range stays invisible");
        Assert.Equal([threeHoursOld.Reference], await References(customer, new FilterBuilder().WithCreatedTo(from)));
        SameItems([threeHoursOld.Reference, twoHoursOld.Reference], await References(customer,
            new FilterBuilder().WithCreatedFrom(threeHoursOld.CreatedAt).WithCreatedTo(oneHourOld.CreatedAt)));
        Assert.Empty(await References(customer, new FilterBuilder().WithCreatedFrom(from).WithCreatedTo(from)));
    }

    [Fact]
    public async Task InstantsBeforeTheGregorianReformAreComparedOnTheProlepticCalendar()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());
        var ticket = await _fixtures.Ticket(customer).Insert();
        await _fixtures.SetCreatedAt(ticket.Id, "0999-12-30 00:00:00+00");
        var year1000 = DateTimeOffset.Parse("1000-01-01T00:00:00Z");

        Assert.Empty(await References(customer, new FilterBuilder().WithCreatedFrom(year1000)));
        Assert.Equal([ticket.Reference], await References(customer, new FilterBuilder().WithCreatedTo(year1000)));
    }

    [Fact]
    public async Task InstantsInTheFirstAndLastSupportedYearsAreAccepted()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var ticket = await _fixtures.Ticket(customer).Insert();
        var firstInstant = DateTimeOffset.Parse("0001-01-01T00:00:00Z");
        var lastInstant = DateTimeOffset.Parse("9999-12-31T23:59:59.999999Z");

        Assert.Equal([ticket.Reference], await References(customer, new FilterBuilder().WithOrganization(organization)
            .WithCreatedFrom(firstInstant).WithCreatedTo(lastInstant).WithDeadlineBefore(lastInstant)));
    }

    [Fact]
    public async Task DeadlineFilterKeepsOpenTicketsStillAwaitingAFirstResponseWhoseDeadlineFallsBeforeTheInstant()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        var alreadyBreached = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        var deadlineInAnHour = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromHours(3)).Insert();
        var deadlineInThreeHours = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromHours(3))
            .AnsweredAfter(TimeSpan.FromMinutes(10)).Insert();
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(3)).ClosedAfter(TimeSpan.FromMinutes(10)).Insert();
        await _fixtures.Ticket(await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4))))
            .CreatedAgo(TimeSpan.FromHours(5)).Insert();
        var inTwoHours = DateTimeOffset.UtcNow + TimeSpan.FromHours(2);
        var anHourAway = deadlineInAnHour.CreatedAt + TimeSpan.FromHours(4);

        SameItems([alreadyBreached.Reference, deadlineInAnHour.Reference],
            await References(customer, new FilterBuilder().WithDeadlineBefore(inTwoHours)),
            "another organization's breached ticket stays invisible");
        Assert.Equal([alreadyBreached.Reference], await References(customer, new FilterBuilder().WithDeadlineBefore(anHourAway)));
        SameItems([alreadyBreached.Reference, deadlineInAnHour.Reference, deadlineInThreeHours.Reference],
            await References(customer, new FilterBuilder().WithDeadlineBefore(inTwoHours + TimeSpan.FromHours(2))));
    }

    [Fact]
    public async Task SlaBreachFilterSeparatesBreachedFromTimelyTickets()
    {
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var unansweredOverdue = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        var answeredLate = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(1))
            .AnsweredAfter(TimeSpan.FromHours(5)).Insert();
        var unansweredInTime = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        var answeredInTime = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(1))
            .AnsweredAfter(TimeSpan.FromHours(1)).Insert();

        SameItems([unansweredOverdue.Reference, answeredLate.Reference],
            await References(customer, InOrganization(organization).WithSlaBreached(true)));
        SameItems([unansweredInTime.Reference, answeredInTime.Reference],
            await References(customer, InOrganization(organization).WithSlaBreached(false)));
    }

    [Fact]
    public async Task TextMatchesFromTheStartOfAWord()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var sap = await _fixtures.Ticket(customer).Title("SAP export fails").Insert();
        var asap = await _fixtures.Ticket(customer).Title("Export does not work").Description("Please fix asap.").Insert();
        var beta = await _fixtures.Ticket(customer).Title("Crash in the (beta) build").Insert();
        var polish = await _fixtures.Ticket(customer).Title("Zażółć gęślą jaźń").Insert();

        Assert.Equal([sap.Reference], await References(customer, InOrganization(organization).WithText("sap")));
        SameItems([sap.Reference, asap.Reference], await References(customer, InOrganization(organization).WithText("expo")));
        Assert.Empty(await References(customer, InOrganization(organization).WithText("port")));
        Assert.Equal([beta.Reference], await References(customer, InOrganization(organization).WithText("(beta)")));
        Assert.Empty(await References(customer, InOrganization(organization).WithText("b.ild")));
        Assert.Equal([polish.Reference], await References(customer, InOrganization(organization).WithText("GĘŚL")));
        Assert.Empty(await References(customer, InOrganization(organization).WithText("żółć")));
    }

    [Fact]
    public async Task TextMatchesTheReferenceExactlyOrAppearsLiterallyInTitleOrDescription()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var discount = await _fixtures.Ticket(customer).Title("Is a 100% discount possible?").Insert();
        var price = await _fixtures.Ticket(customer).Title("Price list").Description("We pay 1000 EUR per month.").Insert();
        var other = await _fixtures.Ticket(customer).Title("Login problem").Insert();

        Assert.Equal([discount.Reference], await References(customer, InOrganization(organization).WithText("100%")));
        Assert.Equal([price.Reference], await References(customer, InOrganization(organization).WithText("PER MONTH")));
        Assert.Equal([other.Reference],
            await References(customer, InOrganization(organization).WithText(other.Reference.ToLowerInvariant())));
        Assert.Equal([price.Reference], await References(customer, InOrganization(organization).WithText("  price  ")));
        SameItems([discount.Reference, price.Reference, other.Reference],
            await References(customer, InOrganization(organization).WithText("   ")));
    }

    [Fact]
    public async Task LongestWaitingFirstAcrossPages()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var waitedTwoHours = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(3))
            .AnsweredAfter(TimeSpan.FromHours(2)).UpdatedAgo(TimeSpan.FromMinutes(1)).Insert();
        var waitingFiveHours = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        var waitingOneHour = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();

        var first = await _queries.List(customer, InOrganization(organization).Build(), new TicketPageRequest(TicketSort.LONGEST_WAITING, 0, 2));
        var second = await _queries.List(customer, InOrganization(organization).Build(), new TicketPageRequest(TicketSort.LONGEST_WAITING, 1, 2));
        var recentlyUpdated = await _queries.List(customer, InOrganization(organization).Build(), FirstPage(10));

        Assert.Equal([waitingFiveHours.Reference, waitedTwoHours.Reference], first.Items.Select(item => item.Reference));
        Assert.Equal([waitingOneHour.Reference], second.Items.Select(item => item.Reference));
        Assert.Equal(3, first.Total);
        Assert.Equal(3, second.Total);
        Assert.Equal([waitedTwoHours.Reference, waitingOneHour.Reference, waitingFiveHours.Reference],
            recentlyUpdated.Items.Select(item => item.Reference));
    }

    [Fact]
    public async Task ResponseDeadlineOrderPutsTicketsAwaitingAFirstResponseFirstEarliestDeadlineFirst()
    {
        var organization = await _fixtures.Organization(TimeSpan.FromHours(4));
        var customer = await _fixtures.Customer(organization);
        var closed = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromDays(2)).ClosedAfter(TimeSpan.FromHours(1))
            .UpdatedAgo(TimeSpan.FromMinutes(1)).Insert();
        var answeredLongAgo = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(3))
            .AnsweredAfter(TimeSpan.FromHours(1)).UpdatedAgo(TimeSpan.FromDays(2)).Insert();
        var answeredRecently = await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(1))
            .AnsweredAfter(TimeSpan.FromHours(1)).UpdatedAgo(TimeSpan.FromMinutes(5)).Insert();
        var deadlineInThreeHours = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(1)).Insert();
        var breached = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(6)).Insert();
        var deadlineInAnHour = await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromHours(3)).Insert();

        var first = await _queries.List(customer, InOrganization(organization).Build(), new TicketPageRequest(TicketSort.RESPONSE_DEADLINE, 0, 4));
        var second = await _queries.List(customer, InOrganization(organization).Build(), new TicketPageRequest(TicketSort.RESPONSE_DEADLINE, 1, 4));

        Assert.Equal([breached.Reference, deadlineInAnHour.Reference, deadlineInThreeHours.Reference, answeredRecently.Reference],
            first.Items.Select(item => item.Reference));
        Assert.Equal([answeredLongAgo.Reference, closed.Reference], second.Items.Select(item => item.Reference));
    }

    [Fact]
    public async Task CountsHoldEachViewAndWhatNeedsAPersonNow()
    {
        var team = await _fixtures.Team();
        var support = await _fixtures.Support(team);
        var customer = await _fixtures.Customer(await _fixtures.Organization(TimeSpan.FromHours(4)));
        // Counts run over the shared database, so only what these tickets add is compared.
        var before = await _queries.Counts(support);
        await _fixtures.Ticket(customer).Team(team).Assignee(support).CreatedAgo(TimeSpan.FromHours(5)).Insert();
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromMinutes(210)).Insert();
        await _fixtures.Ticket(customer).Status("IN_PROGRESS").CreatedAgo(TimeSpan.FromDays(2))
            .AnsweredAfter(TimeSpan.FromHours(6)).Insert();
        await _fixtures.Ticket(customer).Status("RESOLVED").Team(team).Insert();
        await _fixtures.Ticket(customer).CreatedAgo(TimeSpan.FromDays(2)).ClosedAfter(TimeSpan.FromHours(1)).Insert();
        await Conversation(support, customer, "WAITING_FOR_CUSTOMER", true, "customer", "support");
        await Conversation(support, customer, "IN_PROGRESS", true, "support", "customer");

        var after = await _queries.Counts(support);

        Assert.Equal(7, after.All - before.All);
        Assert.Equal(1, after.AssignedToMe - before.AssignedToMe);
        Assert.Equal(2, after.MyTeam - before.MyTeam);
        // Answered late is no longer past the deadline awaiting a response.
        Assert.Equal(1, after.PastDeadline - before.PastDeadline);
        Assert.Equal(1, after.DueWithinHour - before.DueWithinHour);
        // The resolved and the closed ones need no assignee any more; the two conversations have none.
        Assert.Equal(4, after.Unassigned - before.Unassigned);
        Assert.Equal(1, after.UnansweredCustomerComment - before.UnansweredCustomerComment);
    }

    [Fact]
    public async Task CountsAreRefusedToACustomer()
    {
        var customer = await _fixtures.Customer(await _fixtures.Organization());

        var problem = await Assert.ThrowsAsync<ProblemException>(() => _queries.Counts(customer));

        Assert.EndsWith("/ticket/forbidden", problem.Type);
    }

    [Fact]
    public async Task CustomerCountsHoldTheirOrganizationsViewsAndNothingOfAnotherOrganization()
    {
        var organization = await _fixtures.Organization();
        var customer = await _fixtures.Customer(organization);
        var colleague = await _fixtures.Customer(organization);
        var outsider = await _fixtures.Customer(await _fixtures.Organization());
        await _fixtures.Ticket(customer).Status("WAITING_FOR_CUSTOMER").Insert();
        await _fixtures.Ticket(customer).Status("IN_PROGRESS").Insert();
        await _fixtures.Ticket(colleague).Status("WAITING_FOR_CUSTOMER").Insert();
        await _fixtures.Ticket(colleague).Status("RESOLVED").Insert();
        await _fixtures.Ticket(outsider).Status("WAITING_FOR_CUSTOMER").Insert();
        await _fixtures.Ticket(outsider).Insert();

        var counts = await _queries.CustomerCounts(customer);

        // Each view is the organization's: waiting for any of its customers' answer, raised by any of them or by me.
        Assert.Equal(new CustomerTicketCounts(4, 2, 2), counts);
    }

    [Fact]
    public async Task CustomerCountsAreRefusedToSupportStaff()
    {
        var support = await _fixtures.Support(await _fixtures.Team());

        var problem = await Assert.ThrowsAsync<ProblemException>(() => _queries.CustomerCounts(support));

        Assert.EndsWith("/ticket/forbidden", problem.Type);
    }

    [Theory]
    [InlineData("sap", "\\msap")]
    [InlineData("(beta)", "\\(beta\\)")]
    [InlineData("100%", "\\m100\\%")]
    [InlineData("_x.y", "\\m_x\\.y")]
    [InlineData("a b\tc", "\\ma b\tc")]
    [InlineData("żółć ę", "\\mżółć ę")]
    [InlineData("a\\b", "\\ma\\\\b")]
    public void WordStartPatternEscapesEverythingButLettersNumbersUnderscoreAndAsciiWhitespace(string text, string expected)
    {
        Assert.Equal(expected, TicketQueries.FromWordStart(text));
    }

    /// A ticket answered an hour after it was raised a day ago, then the public comments and internal notes in
    /// `turns` order ("support", "customer" or "note"), an hour apart.
    private async Task<Thread> Conversation(Guid support, Guid customer, string status, bool answered, params string[] turns)
    {
        var ticket = _fixtures.Ticket(customer).Status(status).CreatedAgo(TimeSpan.FromDays(1));
        var inserted = await (answered ? ticket.AnsweredAfter(TimeSpan.FromHours(1)) : ticket).Insert();
        DateTimeOffset? lastPublicAt = null;
        for (var turn = 0; turn < turns.Length; turn++)
        {
            var at = inserted.CreatedAt + TimeSpan.FromHours(turn + 1);
            var note = turns[turn] == "note";
            await _fixtures.Comment(inserted.Id, turns[turn] == "customer" ? customer : support, note, turns[turn], at);
            lastPublicAt = note ? lastPublicAt : at;
        }

        return new Thread(inserted, lastPublicAt);
    }

    private sealed record Thread(InsertedTicket Ticket, DateTimeOffset? LastPublicAt);

    private async Task<long> Total(Guid callerId, Attention attention) =>
        (await _queries.List(callerId, new FilterBuilder().WithAttention(attention).Build(), FirstPage(1))).Total;

    private async Task<List<string>> References(Guid callerId, FilterBuilder filter) =>
        (await _queries.List(callerId, filter.Build(), FirstPage(100))).Items.Select(item => item.Reference).ToList();

    private async Task<TicketDetails?> Find(Guid callerId, string reference) =>
        await _queries.Find(await _callers.Current(callerId), reference);

    private async Task<Retrofit.Ticket.Ticket?> FindState(Caller caller, string reference, bool forUpdate)
    {
        await using var connection = await factory.DataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var state = await _queries.FindState(connection, transaction, caller, reference, forUpdate);
        await transaction.CommitAsync();
        return state;
    }

    private static FilterBuilder InOrganization(Guid organizationId) => new FilterBuilder().WithOrganization(organizationId);

    private static TicketPageRequest FirstPage(int size) => new(TicketSort.RECENTLY_UPDATED, 0, size);

    private async Task<TicketSummary> Summary(Guid callerId, InsertedTicket ticket) =>
        (await _queries.Find(await _callers.Current(callerId), ticket.Reference))!.Summary;

    private static void SameItems(IEnumerable<string> expected, IEnumerable<string> actual, string? because = null) =>
        Assert.True(expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal)),
            because ?? "the same references in any order");
}
