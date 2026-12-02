using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Calendars;
using SlaClock.Application.Common;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using SlaClock.Infrastructure.Persistence;

namespace SlaClock.IntegrationTests;

/// <summary>Behaviour that depends on the database: precision, concurrency and uniqueness.</summary>
public sealed class PersistenceTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Clock_state_survives_a_round_trip_to_the_database_exactly()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00:00.1234567Z");
        var created = await api.CreateTicketAsync(customer.Id, Priority.Critical);
        api.SetTime("2026-03-02T09:30:15.5Z");
        await api.ChangeStatusAsync(created.Id, TicketStatus.WaitingOnCustomer);
        api.SetTime("2026-03-02T10:45:20.25Z");
        await api.ChangeStatusAsync(created.Id, TicketStatus.InProgress);

        await using var scope = api.CreateScope();
        var ticket = await scope.ServiceProvider.GetRequiredService<ITicketRepository>().GetByIdAsync(created.Id, includeHistory: true, CT);
        Assert.NotNull(ticket);

        var start = TestApi.At("2026-03-02T09:00:00.1234567Z");
        var paused = TestApi.At("2026-03-02T10:45:20.25Z") - TestApi.At("2026-03-02T09:30:15.5Z");
        var calculator = new BusinessTimeCalculator(BusinessCalendar.CreateSystemDefault());

        Assert.Equal(start, ticket.CreatedAt);
        Assert.Equal(start.UtcTicks, ticket.Resolution.StartedAt.UtcTicks);
        Assert.Equal(TimeSpan.Zero, ticket.Resolution.StartedAt.Offset);
        Assert.Equal(paused, ticket.Resolution.PausedBusinessTime);
        Assert.Equal(calculator.AddBusinessTime(start, TimeSpan.FromMinutes(480) + paused), ticket.Resolution.DueAt);
        Assert.Null(ticket.Resolution.PausedAt);
        Assert.Equal(TestApi.At("2026-03-02T10:45:20.25Z"), ticket.UpdatedAt);
        Assert.Equal(new[] { 1, 2, 3 }, ticket.History.Select(h => h.Sequence).Order());
    }

    [Fact]
    public async Task Concurrent_changes_to_the_same_ticket_are_detected()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var created = await api.CreateTicketAsync(customer.Id, Priority.High);
        await using var first = api.CreateScope();
        await using var second = api.CreateScope();
        var now = TestApi.At("2026-03-02T09:30Z");

        var firstCopy = await Load(first, created.Id);
        var secondCopy = await Load(second, created.Id);
        firstCopy.ChangeStatus(TicketStatus.InProgress, await Calculator(first), now);
        secondCopy.ChangeStatus(TicketStatus.WaitingOnCustomer, await Calculator(second), now);

        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT));

        var stored = await api.GetTicketAsync(created.Id);
        Assert.Equal(TicketStatus.InProgress, stored.Status);
        Assert.Equal(2, stored.History.Count);
    }

    [Fact]
    public async Task A_monitor_pass_conflicts_with_a_status_change_made_meanwhile()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        var created = await api.CreateTicketAsync(customer.Id, Priority.Critical);
        await using var monitorScope = api.CreateScope();
        var monitorCopy = await Load(monitorScope, created.Id);

        api.SetTime("2026-03-02T09:50Z");
        await api.ChangeStatusAsync(created.Id, TicketStatus.InProgress);
        monitorCopy.EvaluateSla(await Calculator(monitorScope), TestApi.At("2026-03-02T09:50Z"), TimeSpan.FromMinutes(30));

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            monitorScope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT));
    }

    [Fact]
    public async Task Duplicate_policy_names_that_race_past_the_check_are_reported_as_duplicates()
    {
        await using var api = TestApi.Start();
        await using var first = api.CreateScope();
        await using var second = api.CreateScope();
        var firstPolicies = first.ServiceProvider.GetRequiredService<ISlaPolicyRepository>();
        var secondPolicies = second.ServiceProvider.GetRequiredService<ISlaPolicyRepository>();

        // Both requests check before either saves, so both checks pass.
        Assert.False(await firstPolicies.NameExistsAsync("Gold", null, CT));
        Assert.False(await secondPolicies.NameExistsAsync("Gold", null, CT));
        firstPolicies.Add(NewPolicy("Gold"));
        secondPolicies.Add(NewPolicy("Gold"));

        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT);
        await Assert.ThrowsAsync<DuplicateDataException>(() =>
            second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT));

        Assert.Single(await api.GetAsync<List<SlaClock.Application.Policies.SlaPolicyResponse>>("/api/sla-policies"));
    }

    [Fact]
    public async Task History_numbering_continues_when_a_change_is_made_without_loading_history()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        var created = await api.CreateTicketAsync(customer.Id, Priority.High);

        await using (var scope = api.CreateScope())
        {
            var ticket = await scope.ServiceProvider.GetRequiredService<ITicketRepository>().GetByIdAsync(created.Id, includeHistory: false, CT);
            Assert.NotNull(ticket);
            Assert.Empty(ticket.History);
            ticket.ChangeStatus(TicketStatus.InProgress, await Calculator(scope), TestApi.At("2026-03-02T09:00Z"));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CT);
        }

        api.SetTime("2026-03-02T09:30Z");
        var resolved = await api.ChangeStatusAsync(created.Id, TicketStatus.Resolved);

        Assert.Equal(
            new[] { (1, TicketChangeType.Created), (2, TicketChangeType.StatusChanged), (3, TicketChangeType.StatusChanged) },
            resolved.History.Select(h => (h.Sequence, h.ChangeType)));
        Assert.Equal("InProgress", resolved.History[2].From);
    }

    [Fact]
    public async Task Enums_and_instants_are_stored_as_readable_text()
    {
        await using var api = TestApi.Start();
        var customer = await api.CreateStandardCustomerAsync();
        api.SetTime("2026-03-02T09:00Z");
        await api.CreateTicketAsync(customer.Id, Priority.Critical);

        await using var scope = api.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SlaClockDbContext>();
        var row = await db.Database
            .SqlQuery<StoredTicketRow>($"SELECT Priority, Status, FirstResponse_DueAt AS DueAt FROM Tickets")
            .SingleAsync(CT);

        Assert.Equal(("Critical", "New"), (row.Priority, row.Status));
        Assert.StartsWith("2026-03-02 10:00:00", row.DueAt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restarting_the_initializer_does_not_duplicate_the_system_calendar()
    {
        await using var api = TestApi.Start();

        await using (var scope = api.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(CT);
        }

        await using var check = api.CreateScope();
        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<SlaClockDbContext>().BusinessCalendars.CountAsync(CT));
    }

    private static async Task<Ticket> Load(AsyncServiceScope scope, Guid id) =>
        await scope.ServiceProvider.GetRequiredService<ITicketRepository>().GetByIdAsync(id, includeHistory: true, CT)
        ?? throw new InvalidOperationException($"Ticket {id} not found.");

    private static Task<BusinessTimeCalculator> Calculator(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<SlaCalendarResolver>().SystemAsync(CT);

    private static SlaPolicy NewPolicy(string name) =>
        SlaPolicy.Create(
            name,
            null,
            [
                new SlaTargetDefinition(Priority.Low, 480, 2400),
                new SlaTargetDefinition(Priority.Medium, 240, 1440),
                new SlaTargetDefinition(Priority.High, 120, 960),
                new SlaTargetDefinition(Priority.Critical, 60, 480),
            ]).Value;

    private sealed record StoredTicketRow(string Priority, string Status, string DueAt);
}
