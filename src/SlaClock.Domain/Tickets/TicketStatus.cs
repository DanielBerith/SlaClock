namespace SlaClock.Domain.Tickets;

public enum TicketStatus
{
    New = 1,
    InProgress = 2,
    WaitingOnCustomer = 3,
    Resolved = 4,
    Closed = 5,
}

/// <summary>The allowed status workflow. One table, so new transitions (e.g. reopening) are a one-line change.</summary>
public static class TicketStatusTransitions
{
    private static readonly Dictionary<TicketStatus, TicketStatus[]> Allowed = new()
    {
        [TicketStatus.New] = [TicketStatus.InProgress, TicketStatus.WaitingOnCustomer, TicketStatus.Resolved],
        [TicketStatus.InProgress] = [TicketStatus.WaitingOnCustomer, TicketStatus.Resolved],
        [TicketStatus.WaitingOnCustomer] = [TicketStatus.InProgress, TicketStatus.Resolved],

        // Reopening (Resolved -> InProgress) is a planned feature; it will need to restart the resolution timer.
        [TicketStatus.Resolved] = [TicketStatus.Closed],
        [TicketStatus.Closed] = [],
    };

    public static bool IsAllowed(TicketStatus from, TicketStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    public static IReadOnlyList<TicketStatus> AllowedFrom(TicketStatus from) =>
        Allowed.TryGetValue(from, out var targets) ? targets : [];
}
