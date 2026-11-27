using SlaClock.Application.Common;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Application.Abstractions.Persistence;

public interface ISlaPolicyRepository
{
    Task<SlaPolicy?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<SlaPolicy>> ListAsync(CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Case-insensitive name check, optionally ignoring one policy (the one being updated).</summary>
    Task<bool> NameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken);

    void Add(SlaPolicy policy);
}

public interface ICustomerRepository
{
    Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Customer>> ListAsync(CancellationToken cancellationToken);

    void Add(Customer customer);
}

public interface IBusinessCalendarRepository
{
    /// <summary>The system-wide calendar. It always exists; the database initializer creates it.</summary>
    Task<BusinessCalendar> GetSystemCalendarAsync(CancellationToken cancellationToken);
}

public sealed record TicketFilter(TicketStatus? Status, Priority? Priority, Guid? CustomerId, bool? IsBreached);

public interface ITicketRepository
{
    Task<Ticket?> GetByIdAsync(Guid id, bool includeHistory, CancellationToken cancellationToken);

    /// <summary>Newest first. Returned tickets are read-only snapshots (not tracked).</summary>
    Task<PagedResult<Ticket>> ListAsync(TicketFilter filter, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>
    /// Open tickets with at least one clock that is running, not yet flagged as breached, and due on or
    /// before <paramref name="dueBy"/>.
    /// </summary>
    Task<IReadOnlyList<Ticket>> ListWithRunningClockDueByAsync(DateTimeOffset dueBy, CancellationToken cancellationToken);

    void Add(Ticket ticket);
}

public interface IUnitOfWork
{
    /// <summary>
    /// Commits pending changes, then publishes the domain events raised by the changed aggregates.
    /// Throws <see cref="ConcurrencyConflictException"/> if another request changed the same data.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
