using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SlaClock.Application.Abstractions.Events;
using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Common;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Infrastructure.Persistence;

internal sealed class SlaPolicyRepository(SlaClockDbContext db) : ISlaPolicyRepository
{
    public Task<SlaPolicy?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.SlaPolicies.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SlaPolicy>> ListAsync(CancellationToken cancellationToken) =>
        await db.SlaPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(cancellationToken);

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        db.SlaPolicies.AnyAsync(p => p.Id == id, cancellationToken);

    public Task<bool> NameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken)
    {
        var normalized = name.Trim().ToLower();
        return db.SlaPolicies.AnyAsync(
            p => p.Name.ToLower() == normalized && (excludingId == null || p.Id != excludingId),
            cancellationToken);
    }

    public void Add(SlaPolicy policy) => db.SlaPolicies.Add(policy);
}

internal sealed class CustomerRepository(SlaClockDbContext db) : ICustomerRepository
{
    public Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.Customers.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Customer>> ListAsync(CancellationToken cancellationToken) =>
        await db.Customers.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);

    public void Add(Customer customer) => db.Customers.Add(customer);
}

internal sealed class BusinessCalendarRepository(SlaClockDbContext db) : IBusinessCalendarRepository
{
    public async Task<BusinessCalendar> GetSystemCalendarAsync(CancellationToken cancellationToken) =>
        await db.BusinessCalendars.SingleOrDefaultAsync(c => c.Id == BusinessCalendar.SystemCalendarId, cancellationToken)
        ?? throw new InvalidOperationException("The system business calendar is missing. Run the database initializer.");
}

internal sealed class TicketRepository(SlaClockDbContext db) : ITicketRepository
{
    public Task<Ticket?> GetByIdAsync(Guid id, bool includeHistory, CancellationToken cancellationToken)
    {
        IQueryable<Ticket> query = db.Tickets;
        if (includeHistory)
        {
            query = query.Include(t => t.History);
        }

        return query.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public async Task<PagedResult<Ticket>> ListAsync(TicketFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Tickets.AsNoTracking();

        if (filter.Status is { } status)
        {
            query = query.Where(t => t.Status == status);
        }

        if (filter.Priority is { } priority)
        {
            query = query.Where(t => t.Priority == priority);
        }

        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(t => t.CustomerId == customerId);
        }

        if (filter.IsBreached is { } breached)
        {
            query = breached
                ? query.Where(t => t.FirstResponse.BreachedAt != null || t.Resolution.BreachedAt != null)
                : query.Where(t => t.FirstResponse.BreachedAt == null && t.Resolution.BreachedAt == null);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<Ticket>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<Ticket>> ListWithRunningClockDueByAsync(DateTimeOffset dueBy, CancellationToken cancellationToken) =>
        await db.Tickets
            .Where(t => t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed)
            .Where(t =>
                (t.FirstResponse.StoppedAt == null && t.FirstResponse.PausedAt == null
                    && t.FirstResponse.BreachedAt == null && t.FirstResponse.DueAt <= dueBy)
                || (t.Resolution.StoppedAt == null && t.Resolution.PausedAt == null
                    && t.Resolution.BreachedAt == null && t.Resolution.DueAt <= dueBy))
            .ToListAsync(cancellationToken);

    public void Add(Ticket ticket) => db.Tickets.Add(ticket);
}

internal sealed class UnitOfWork(SlaClockDbContext db, IDomainEventDispatcher dispatcher) : IUnitOfWork
{
    // SQLITE_CONSTRAINT_UNIQUE (extended result code).
    private const int SqliteUniqueConstraint = 2067;

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        var aggregates = db.ChangeTracker.Entries<AggregateRoot>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();
        var domainEvents = aggregates.SelectMany(a => a.DomainEvents).ToList();

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(
                "The data was changed by another request. Reload it and try again.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteExtendedErrorCode: SqliteUniqueConstraint })
        {
            // Two requests changing the same ticket both append history entry N+1. EF inserts the entry
            // before updating the ticket, so the clash surfaces here rather than as a version mismatch;
            // it is still a concurrent update of the ticket.
            if (ex.Entries.Any(e => e.Entity is TicketHistoryEntry))
            {
                throw new ConcurrencyConflictException(
                    "The ticket was changed by another request. Reload it and try again.", ex);
            }

            throw new DuplicateDataException(
                "A value that must be unique is already in use. Reload the data and try again.", ex);
        }

        // Published after commit, in process. A transactional outbox would make this durable.
        aggregates.ForEach(a => a.ClearDomainEvents());
        if (domainEvents.Count > 0)
        {
            await dispatcher.DispatchAsync(domainEvents, cancellationToken);
        }
    }
}
