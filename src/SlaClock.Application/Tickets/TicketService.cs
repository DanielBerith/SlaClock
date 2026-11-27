using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Calendars;
using SlaClock.Application.Common;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;
using SlaClock.Domain.Tickets;

namespace SlaClock.Application.Tickets;

public sealed class TicketService(
    ITicketRepository tickets,
    ICustomerRepository customers,
    ISlaPolicyRepository policies,
    SlaCalendarResolver calendars,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public async Task<Result<TicketResponse>> CreateAsync(CreateTicketRequest request, CancellationToken cancellationToken)
    {
        var customer = await customers.GetByIdAsync(request.CustomerId, cancellationToken);
        if (customer is null)
        {
            return ApplicationErrors.CustomerReferenceNotFound(request.CustomerId);
        }

        var policy = await policies.GetByIdAsync(customer.SlaPolicyId, cancellationToken)
            ?? throw new InvalidOperationException($"Customer {customer.Id} references missing SLA policy {customer.SlaPolicyId}.");

        var calculator = await calendars.ForCustomerAsync(customer.Id, cancellationToken);
        var created = Ticket.Create(
            customer,
            policy,
            request.Title,
            request.Description,
            request.Priority,
            calculator,
            timeProvider.GetUtcNow());

        if (created.IsFailure)
        {
            return created.Error;
        }

        tickets.Add(created.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TicketResponse.From(created.Value);
    }

    public async Task<Result<TicketResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var ticket = await tickets.GetByIdAsync(id, includeHistory: true, cancellationToken);
        return ticket is null ? ApplicationErrors.TicketNotFound(id) : TicketResponse.From(ticket);
    }

    public async Task<Result<PagedResult<TicketSummaryResponse>>> ListAsync(TicketListQuery query, CancellationToken cancellationToken)
    {
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? DefaultPageSize;

        if (page < 1)
        {
            return ApplicationErrors.OutOfRange("Ticket.InvalidPage", "page", 1, int.MaxValue);
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            return ApplicationErrors.OutOfRange("Ticket.InvalidPageSize", "pageSize", 1, MaxPageSize);
        }

        var filter = new TicketFilter(query.Status, query.Priority, query.CustomerId, query.Breached);
        var result = await tickets.ListAsync(filter, page, pageSize, cancellationToken);
        return result.Map(TicketSummaryResponse.From);
    }

    public Task<Result<TicketResponse>> ChangeStatusAsync(Guid id, ChangeTicketStatusRequest request, CancellationToken cancellationToken) =>
        MutateAsync(id, (ticket, calculator, now) => Task.FromResult(ticket.ChangeStatus(request.Status, calculator, now)), cancellationToken);

    public Task<Result<TicketResponse>> RecordFirstResponseAsync(Guid id, CancellationToken cancellationToken) =>
        MutateAsync(id, (ticket, _, now) => Task.FromResult(ticket.RecordFirstResponse(now)), cancellationToken);

    public Task<Result<TicketResponse>> ChangePriorityAsync(Guid id, ChangeTicketPriorityRequest request, CancellationToken cancellationToken) =>
        MutateAsync(
            id,
            async (ticket, calculator, now) =>
            {
                var policy = await policies.GetByIdAsync(ticket.SlaPolicyId, cancellationToken)
                    ?? throw new InvalidOperationException($"Ticket {ticket.Id} references missing SLA policy {ticket.SlaPolicyId}.");
                return ticket.ChangePriority(request.Priority, policy, calculator, now);
            },
            cancellationToken);

    private async Task<Result<TicketResponse>> MutateAsync(
        Guid id,
        Func<Ticket, BusinessTimeCalculator, DateTimeOffset, Task<Result>> change,
        CancellationToken cancellationToken)
    {
        var ticket = await tickets.GetByIdAsync(id, includeHistory: true, cancellationToken);
        if (ticket is null)
        {
            return ApplicationErrors.TicketNotFound(id);
        }

        var calculator = await calendars.ForCustomerAsync(ticket.CustomerId, cancellationToken);
        var result = await change(ticket, calculator, timeProvider.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TicketResponse.From(ticket);
    }
}
