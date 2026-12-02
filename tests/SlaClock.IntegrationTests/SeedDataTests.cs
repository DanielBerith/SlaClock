using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Calendars;
using SlaClock.Application.Customers;
using SlaClock.Application.Policies;
using SlaClock.Application.Tickets;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Domain.Tickets.Events;
using SlaClock.Infrastructure.Persistence;

namespace SlaClock.IntegrationTests;

/// <summary>
/// The demo seed runs at the fake clock's start, Monday 2 March 2026 08:00 UTC (before opening), so
/// every "N business minutes ago" timestamp falls on the previous Friday or earlier.
/// </summary>
public sealed class SeedDataTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_demo_seed_creates_policies_customers_and_holidays()
    {
        await using var api = TestApi.Start(seedDemoData: true);

        var policies = await api.GetAsync<List<SlaPolicyResponse>>("/api/sla-policies");
        var customers = await api.GetAsync<List<CustomerResponse>>("/api/customers");
        var calendar = await api.GetAsync<BusinessCalendarResponse>("/api/calendar");

        Assert.Equal(new[] { "Premium", "Standard" }, policies.Select(p => p.Name));
        Assert.Equal(new[] { "Contoso Ltd", "Fabrikam Inc", "Northwind Traders" }, customers.Select(c => c.Name));
        Assert.Equal(
            new[] { new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 25), new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 25) },
            calendar.Holidays.Select(h => h.Date));
    }

    [Fact]
    public async Task The_demo_tickets_cover_each_sla_case()
    {
        await using var api = TestApi.Start(seedDemoData: true);

        var tickets = (await api.ListTicketsAsync("?pageSize=100")).Items.ToDictionary(t => t.Title);

        Assert.Equal(10, tickets.Count);
        Assert.Equal(
            new Dictionary<string, TicketStatus>
            {
                ["Typo on the pricing page"] = TicketStatus.New,
                ["Checkout fails with HTTP 500"] = TicketStatus.New,
                ["Monthly report export times out"] = TicketStatus.New,
                ["SSO login loop for some users"] = TicketStatus.InProgress,
                ["Webhook deliveries delayed"] = TicketStatus.WaitingOnCustomer,
                ["CSV import rejects valid dates"] = TicketStatus.InProgress,
                ["Password reset email not arriving"] = TicketStatus.Resolved,
                ["Payments API returning 429s"] = TicketStatus.Resolved,
                ["Add VAT number to invoices"] = TicketStatus.Closed,
                ["Dashboard charts not loading"] = TicketStatus.InProgress,
            },
            tickets.ToDictionary(t => t.Key, t => t.Value.Status));

        Assert.True(tickets["Webhook deliveries delayed"].IsResolutionPaused);
        Assert.True(tickets["Payments API returning 429s"].IsBreached);
        Assert.False(tickets["Password reset email not arriving"].IsBreached);

        var import = await api.GetTicketAsync(tickets["CSV import rejects valid dates"].Id);
        Assert.Equal(120, import.Resolution.PausedBusinessMinutes);

        var dashboard = await api.GetTicketAsync(tickets["Dashboard charts not loading"].Id);
        Assert.Equal(Priority.High, dashboard.Priority);
        Assert.Contains(dashboard.History, h => h.ChangeType == TicketChangeType.PriorityChanged && h.From == "Low" && h.To == "High");
    }

    [Fact]
    public async Task The_first_monitor_run_after_seeding_flags_the_overdue_ticket_and_warns_about_the_urgent_one()
    {
        await using var api = TestApi.Start(seedDemoData: true);
        var tickets = (await api.ListTicketsAsync("?pageSize=100")).Items.ToDictionary(t => t.Title);

        var result = await api.RunMonitorAsync();

        Assert.Equal((2, 1, 1), (result.TicketsEvaluated, result.BreachesDetected, result.AtRiskDetected));
        var breach = Assert.Single(api.Events.Of<TicketSlaBreachedEvent>());
        Assert.Equal((tickets["Monthly report export times out"].Id, SlaTimerKind.FirstResponse), (breach.TicketId, breach.Clock));
        var warning = Assert.Single(api.Events.Of<TicketSlaAtRiskEvent>());
        Assert.Equal((tickets["Checkout fails with HTTP 500"].Id, 10), (warning.TicketId, warning.BusinessMinutesRemaining));

        var breached = (await api.ListTicketsAsync("?breached=true")).Items.Select(t => t.Title).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Monthly report export times out", "Payments API returning 429s" }, breached);

        var dueSoon = Assert.Single(await api.DueSoonAsync(30));
        Assert.Equal(("Checkout fails with HTTP 500", TestApi.At("2026-03-02T09:10Z")), (dueSoon.Title, dueSoon.DueAt));
    }

    [Fact]
    public async Task Seeding_is_skipped_when_data_already_exists()
    {
        await using var api = TestApi.Start(seedDemoData: true);

        await using (var scope = api.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(CT);
        }

        await using var check = api.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<SlaClockDbContext>();
        Assert.Equal(2, await db.SlaPolicies.CountAsync(CT));
        Assert.Equal(3, await db.Customers.CountAsync(CT));
        Assert.Equal(10, await db.Tickets.CountAsync(CT));
    }

    [Fact]
    public async Task Seeding_publishes_no_events_for_historical_changes()
    {
        await using var api = TestApi.Start(seedDemoData: true);

        await api.ListTicketsAsync(); // make sure the host has fully started

        Assert.Empty(api.Events.All);
    }
}
