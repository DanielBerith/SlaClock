using SlaClock.Domain.Common;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Application.Tickets;

public sealed record CreateTicketRequest(Guid CustomerId, string? Title, string? Description, Priority Priority);

public sealed record ChangeTicketStatusRequest(TicketStatus Status);

public sealed record ChangeTicketPriorityRequest(Priority Priority);

/// <summary>Query-string filters for listing tickets. All optional.</summary>
public sealed record TicketListQuery(
    TicketStatus? Status,
    Priority? Priority,
    Guid? CustomerId,
    bool? Breached,
    int? Page,
    int? PageSize);

/// <summary>Stored state of one SLA clock. For live remaining time use the ticket's SLA endpoint.</summary>
public sealed record SlaTimerResponse(
    int TargetMinutes,
    DateTimeOffset DueAt,
    DateTimeOffset? StoppedAt,
    DateTimeOffset? PausedAt,
    int PausedBusinessMinutes,
    bool IsBreached,
    DateTimeOffset? BreachedAt)
{
    internal static SlaTimerResponse From(SlaTimer timer) => new(
        timer.TargetMinutes,
        timer.DueAt,
        timer.StoppedAt,
        timer.PausedAt,
        timer.PausedBusinessTime.ToWholeMinutes(),
        timer.IsBreached,
        timer.BreachedAt);
}

public sealed record TicketHistoryEntryResponse(
    int Sequence,
    DateTimeOffset OccurredAt,
    TicketChangeType ChangeType,
    string? From,
    string To);

public sealed record TicketResponse(
    Guid Id,
    Guid CustomerId,
    Guid SlaPolicyId,
    string Title,
    string? Description,
    Priority Priority,
    TicketStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? ClosedAt,
    SlaTimerResponse FirstResponse,
    SlaTimerResponse Resolution,
    IReadOnlyList<TicketStatus> AllowedTransitions,
    IReadOnlyList<TicketHistoryEntryResponse> History)
{
    internal static TicketResponse From(Ticket ticket) => new(
        ticket.Id,
        ticket.CustomerId,
        ticket.SlaPolicyId,
        ticket.Title,
        ticket.Description,
        ticket.Priority,
        ticket.Status,
        ticket.CreatedAt,
        ticket.UpdatedAt,
        ticket.ResolvedAt,
        ticket.ClosedAt,
        SlaTimerResponse.From(ticket.FirstResponse),
        SlaTimerResponse.From(ticket.Resolution),
        ticket.AllowedTransitions,
        ticket.History
            .OrderBy(h => h.Sequence)
            .Select(h => new TicketHistoryEntryResponse(h.Sequence, h.OccurredAt, h.ChangeType, h.FromValue, h.ToValue))
            .ToList());
}

public sealed record TicketSummaryResponse(
    Guid Id,
    Guid CustomerId,
    string Title,
    Priority Priority,
    TicketStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset FirstResponseDueAt,
    DateTimeOffset? FirstRespondedAt,
    DateTimeOffset ResolutionDueAt,
    DateTimeOffset? ResolvedAt,
    bool IsResolutionPaused,
    bool IsBreached)
{
    internal static TicketSummaryResponse From(Ticket ticket) => new(
        ticket.Id,
        ticket.CustomerId,
        ticket.Title,
        ticket.Priority,
        ticket.Status,
        ticket.CreatedAt,
        ticket.FirstResponse.DueAt,
        ticket.FirstResponse.StoppedAt,
        ticket.Resolution.DueAt,
        ticket.ResolvedAt,
        ticket.Resolution.IsPaused,
        ticket.IsBreached);
}
