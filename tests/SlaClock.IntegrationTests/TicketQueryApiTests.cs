using System.Net;
using SlaClock.Application.Tickets;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.IntegrationTests;

public sealed class TicketQueryApiTests
{
    [Fact]
    public async Task Tickets_are_listed_newest_first_with_paging_metadata()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        for (var i = 1; i <= 5; i++)
        {
            api.SetTime($"2026-03-02T09:{i * 10:00}Z");
            await api.CreateTicketAsync(customer.Id, Priority.Medium, $"Ticket {i}");
        }

        var first = await api.ListTicketsAsync("?pageSize=2");
        var last = await api.ListTicketsAsync("?page=3&pageSize=2");
        var beyond = await api.ListTicketsAsync("?page=4&pageSize=2");

        Assert.Equal(new[] { "Ticket 5", "Ticket 4" }, first.Items.Select(t => t.Title));
        Assert.Equal((1, 2, 5, 3), (first.Page, first.PageSize, first.TotalCount, first.TotalPages));
        Assert.Equal("Ticket 1", Assert.Single(last.Items).Title);
        Assert.Empty(beyond.Items);
        Assert.Equal(5, beyond.TotalCount);
    }

    [Fact]
    public async Task The_default_page_size_is_twenty()
    {
        await using var api = TestApi.Start();

        var page = await api.ListTicketsAsync();

        Assert.Equal((1, TicketService.DefaultPageSize, 0, 0), (page.Page, page.PageSize, page.TotalCount, page.TotalPages));
    }

    [Fact]
    public async Task Filters_on_status_priority_and_customer_combine()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();
        var contoso = await api.CreateCustomerAsync(policy.Id, "Contoso");
        var fabrikam = await api.CreateCustomerAsync(policy.Id, "Fabrikam");
        await api.CreateTicketAsync(contoso.Id, Priority.High, "C-High-New");
        var contosoLow = await api.CreateTicketAsync(contoso.Id, Priority.Low, "C-Low-InProgress");
        var fabrikamHigh = await api.CreateTicketAsync(fabrikam.Id, Priority.High, "F-High-InProgress");
        await api.CreateTicketAsync(fabrikam.Id, Priority.Critical, "F-Critical-New");
        await api.ChangeStatusAsync(contosoLow.Id, TicketStatus.InProgress);
        await api.ChangeStatusAsync(fabrikamHigh.Id, TicketStatus.InProgress);

        Assert.Equal(new[] { "C-Low-InProgress", "F-High-InProgress" }, await Titles(api, "?status=InProgress"));
        Assert.Equal(new[] { "C-High-New", "F-High-InProgress" }, await Titles(api, "?priority=High"));
        Assert.Equal(new[] { "C-High-New" }, await Titles(api, $"?customerId={contoso.Id}&priority=High"));
        Assert.Equal(new[] { "F-Critical-New" }, await Titles(api, $"?status=New&customerId={fabrikam.Id}"));
        Assert.Empty(await Titles(api, "?status=Closed"));
    }

    [Fact]
    public async Task The_breached_filter_reflects_the_flags_set_by_the_monitor()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var critical = await api.CreateTicketAsync(customer.Id, Priority.Critical, "Critical");
        await api.CreateTicketAsync(customer.Id, Priority.Low, "Low");

        api.SetTime("2026-03-02T10:30Z");
        Assert.Empty(await Titles(api, "?breached=true")); // overdue, but not flagged until the monitor runs
        await api.RunMonitorAsync();

        var breached = await api.ListTicketsAsync("?breached=true");
        Assert.Equal(critical.Id, Assert.Single(breached.Items).Id);
        Assert.True(breached.Items[0].IsBreached);
        Assert.Equal(new[] { "Low" }, await Titles(api, "?breached=false"));
    }

    [Theory]
    [InlineData("?page=0", "Ticket.InvalidPage")]
    [InlineData("?page=-3", "Ticket.InvalidPage")]
    [InlineData("?pageSize=0", "Ticket.InvalidPageSize")]
    [InlineData("?pageSize=101", "Ticket.InvalidPageSize")]
    public async Task Invalid_paging_is_a_validation_problem(string query, string expectedCode)
    {
        await using var api = TestApi.Start();

        var problem = await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/tickets{query}"), HttpStatusCode.BadRequest);

        Assert.Equal(expectedCode, problem.Code);
    }

    [Theory]
    [InlineData("?status=Pending")]
    [InlineData("?priority=Urgent")]
    [InlineData("?customerId=not-a-guid")]
    [InlineData("?breached=maybe")]
    [InlineData("?page=first")]
    public async Task Unparseable_filters_are_bad_requests(string query)
    {
        await using var api = TestApi.Start();

        await TestApi.ExpectStatusAsync(api.GetRawAsync($"/api/tickets{query}"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Every_ticket_endpoint_returns_404_for_an_unknown_ticket()
    {
        await using var api = TestApi.Start();
        var id = Guid.NewGuid();

        var problems = new[]
        {
            await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/tickets/{id}"), HttpStatusCode.NotFound),
            await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/tickets/{id}/sla"), HttpStatusCode.NotFound),
            await TestApi.ExpectProblemAsync(api.PutRawAsync($"/api/tickets/{id}/status", new ChangeTicketStatusRequest(TicketStatus.InProgress)), HttpStatusCode.NotFound),
            await TestApi.ExpectProblemAsync(api.PutRawAsync($"/api/tickets/{id}/priority", new ChangeTicketPriorityRequest(Priority.High)), HttpStatusCode.NotFound),
            await TestApi.ExpectProblemAsync(api.PostRawAsync($"/api/tickets/{id}/first-response"), HttpStatusCode.NotFound),
        };

        Assert.All(problems, p => Assert.Equal("Ticket.NotFound", p.Code));
    }

    [Fact]
    public async Task Due_soon_lists_running_clocks_soonest_first_and_skips_paused_or_finished_ones()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var responded = await api.CreateTicketAsync(customer.Id, Priority.Critical, "Responded"); // resolution due 17:00
        var fresh = await api.CreateTicketAsync(customer.Id, Priority.High, "Fresh"); // response due 11:00
        var waiting = await api.CreateTicketAsync(customer.Id, Priority.Critical, "Waiting");
        var resolved = await api.CreateTicketAsync(customer.Id, Priority.Critical, "Resolved");

        api.SetTime("2026-03-02T09:05Z");
        await api.RecordFirstResponseAsync(waiting.Id);
        api.SetTime("2026-03-02T09:10Z");
        await api.RecordFirstResponseAsync(responded.Id);
        api.SetTime("2026-03-02T09:20Z");
        await api.ChangeStatusAsync(resolved.Id, TicketStatus.Resolved);
        api.SetTime("2026-03-02T09:30Z");
        await api.ChangeStatusAsync(waiting.Id, TicketStatus.WaitingOnCustomer);
        api.SetTime("2026-03-02T10:30Z");

        var nextHour = await api.DueSoonAsync(60);
        var nextDay = await api.DueSoonAsync(480);

        var soonest = Assert.Single(nextHour);
        Assert.Equal((fresh.Id, SlaTimerKind.FirstResponse, 30), (soonest.TicketId, soonest.Clock, soonest.BusinessMinutesRemaining));
        Assert.Equal(
            new[] { (fresh.Id, SlaTimerKind.FirstResponse, 30), (responded.Id, SlaTimerKind.Resolution, 390) },
            nextDay.Select(d => (d.TicketId, d.Clock, d.BusinessMinutesRemaining)));
        Assert.Equal("Fresh", nextDay[0].Title);
        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), nextDay[0].DueAt);
    }

    [Fact]
    public async Task Due_soon_counts_business_minutes_across_a_weekend()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-06T16:30Z"); // Friday
        var ticket = await api.CreateTicketAsync(customer.Id, Priority.Critical); // response due Monday 09:30

        api.SetTime("2026-03-06T16:50Z"); // 10 minutes left on Friday + 30 on Monday
        var within45 = await api.DueSoonAsync(45);
        var within30 = await api.DueSoonAsync(30);

        Assert.Equal(TestApi.At("2026-03-09T09:30Z"), ticket.FirstResponse.DueAt);
        Assert.Equal(40, Assert.Single(within45).BusinessMinutesRemaining);
        Assert.Empty(within30);
    }

    [Fact]
    public async Task Due_soon_excludes_clocks_that_are_already_overdue()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        await api.CreateTicketAsync(customer.Id, Priority.Critical);

        api.SetTime("2026-03-02T10:01Z");

        Assert.Empty(await api.DueSoonAsync(30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(43_201)]
    public async Task The_due_soon_window_is_validated(int minutes)
    {
        await using var api = TestApi.Start();

        var problem = await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/tickets/due-soon?withinMinutes={minutes}"), HttpStatusCode.BadRequest);

        Assert.Equal("Sla.InvalidWindow", problem.Code);
    }

    [Fact]
    public async Task The_due_soon_window_defaults_to_sixty_minutes()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        await api.CreateTicketAsync(customer.Id, Priority.Critical); // due 10:00
        await api.CreateTicketAsync(customer.Id, Priority.High); // due 11:00

        var defaults = await api.GetAsync<List<SlaClock.Application.Sla.DueSoonResponse>>("/api/tickets/due-soon");

        Assert.Equal(60, Assert.Single(defaults).BusinessMinutesRemaining);
    }

    private static async Task<string[]> Titles(TestApi api, string query) =>
        (await api.ListTicketsAsync(query)).Items.Select(t => t.Title).Order(StringComparer.Ordinal).ToArray();
}
