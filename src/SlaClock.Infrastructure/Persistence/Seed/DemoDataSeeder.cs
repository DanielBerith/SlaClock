using Microsoft.EntityFrameworkCore;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Infrastructure.Persistence.Seed;

/// <summary>
/// Demo data built through the domain model. Ticket timestamps are set a number of business minutes
/// before the seeding time, so every case shows the intended SLA state whenever the seed runs (even on
/// a weekend). The SLA monitor then flags the overdue ones on its first run, raising real events.
/// </summary>
internal sealed class DemoDataSeeder(SlaClockDbContext db, DateTimeOffset now)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        var calendar = await db.BusinessCalendars.SingleAsync(c => c.Id == BusinessCalendar.SystemCalendarId, cancellationToken);
        foreach (var year in new[] { now.Year, now.Year + 1 })
        {
            AddHolidayIfMissing(calendar, new DateOnly(year, 1, 1), "New Year's Day");
            AddHolidayIfMissing(calendar, new DateOnly(year, 12, 25), "Christmas Day");
        }

        var calculator = new BusinessTimeCalculator(calendar);
        DateTimeOffset Ago(int businessMinutes) => calculator.SubtractBusinessTime(now, TimeSpan.FromMinutes(businessMinutes));

        var standard = Ensure(SlaPolicy.Create("Standard", "Business-hours support for most contracts.",
        [
            new(Priority.Low, 480, 2400),
            new(Priority.Medium, 240, 1440),
            new(Priority.High, 120, 960),
            new(Priority.Critical, 60, 480),
        ]));
        var premium = Ensure(SlaPolicy.Create("Premium", "Faster targets for premium contracts.",
        [
            new(Priority.Low, 240, 1440),
            new(Priority.Medium, 120, 960),
            new(Priority.High, 60, 480),
            new(Priority.Critical, 30, 240),
        ]));

        var contoso = Ensure(Customer.Create("Contoso Ltd", premium.Id));
        var fabrikam = Ensure(Customer.Create("Fabrikam Inc", standard.Id));
        var northwind = Ensure(Customer.Create("Northwind Traders", standard.Id));

        Ticket Open(Customer customer, SlaPolicy policy, string title, Priority priority, int createdMinutesAgo) =>
            Ensure(Ticket.Create(customer, policy, title, null, priority, calculator, Ago(createdMinutesAgo)));

        void Status(Ticket ticket, TicketStatus status, int minutesAgo) =>
            Ensure(ticket.ChangeStatus(status, calculator, Ago(minutesAgo)));

        void Respond(Ticket ticket, int minutesAgo) => Ensure(ticket.RecordFirstResponse(Ago(minutesAgo)));

        // Running, plenty of time left.
        var typo = Open(fabrikam, standard, "Typo on the pricing page", Priority.Low, 15);

        // First response due in about 10 minutes: shows up in due-soon and raises an at-risk event.
        var checkout = Open(contoso, premium, "Checkout fails with HTTP 500", Priority.Critical, 20);

        // First response overdue by 30 minutes: the monitor flags it as breached.
        var export = Open(northwind, standard, "Monthly report export times out", Priority.High, 150);

        // Responded within target and being worked on.
        var sso = Open(fabrikam, standard, "SSO login loop for some users", Priority.Medium, 300);
        Respond(sso, 260);
        Status(sso, TicketStatus.InProgress, 260);

        // Waiting on the customer: resolution clock paused.
        var webhooks = Open(contoso, premium, "Webhook deliveries delayed", Priority.High, 200);
        Respond(webhooks, 185);
        Status(webhooks, TicketStatus.InProgress, 185);
        Status(webhooks, TicketStatus.WaitingOnCustomer, 90);

        // Waited 120 business minutes, then resumed: resolution deadline pushed out by 120 minutes.
        var import = Open(northwind, standard, "CSV import rejects valid dates", Priority.Medium, 600);
        Respond(import, 560);
        Status(import, TicketStatus.InProgress, 560);
        Status(import, TicketStatus.WaitingOnCustomer, 500);
        Status(import, TicketStatus.InProgress, 380);

        // Resolved within SLA.
        var reset = Open(fabrikam, standard, "Password reset email not arriving", Priority.High, 400);
        Respond(reset, 380);
        Status(reset, TicketStatus.InProgress, 380);
        Status(reset, TicketStatus.Resolved, 100);

        // Resolved after 380 minutes against a 240-minute target: resolution breached.
        var payments = Open(contoso, premium, "Payments API returning 429s", Priority.Critical, 500);
        Respond(payments, 480);
        Status(payments, TicketStatus.InProgress, 480);
        Status(payments, TicketStatus.Resolved, 120);

        // Closed.
        var vat = Open(northwind, standard, "Add VAT number to invoices", Priority.Low, 900);
        Respond(vat, 800);
        Status(vat, TicketStatus.InProgress, 800);
        Status(vat, TicketStatus.Resolved, 300);
        Status(vat, TicketStatus.Closed, 200);

        // Escalated from Low to High: deadlines recalculated from the original creation time.
        var dashboard = Open(fabrikam, standard, "Dashboard charts not loading", Priority.Low, 90);
        Respond(dashboard, 80);
        Status(dashboard, TicketStatus.InProgress, 80);
        Ensure(dashboard.ChangePriority(Priority.High, standard, calculator, Ago(30)));

        Ticket[] tickets = [typo, checkout, export, sso, webhooks, import, reset, payments, vat, dashboard];

        db.SlaPolicies.AddRange(standard, premium);
        db.Customers.AddRange(contoso, fabrikam, northwind);
        db.Tickets.AddRange(tickets);
        await db.SaveChangesAsync(cancellationToken);

        // Events raised while building historical demo data are not real-time; don't publish them.
        foreach (var ticket in tickets)
        {
            ticket.ClearDomainEvents();
        }
    }

    private static void AddHolidayIfMissing(BusinessCalendar calendar, DateOnly date, string name)
    {
        if (calendar.Holidays.All(h => h.Date != date))
        {
            Ensure(calendar.AddHoliday(date, name));
        }
    }

    private static T Ensure<T>(Result<T> result) =>
        result.IsSuccess ? result.Value : throw new InvalidOperationException($"Seeding failed: {result.Error.Message}");

    private static void Ensure(Result result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Seeding failed: {result.Error.Message}");
        }
    }
}
