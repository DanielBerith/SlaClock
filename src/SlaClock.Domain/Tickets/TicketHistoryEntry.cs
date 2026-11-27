using SlaClock.Domain.Common;

namespace SlaClock.Domain.Tickets;

public enum TicketChangeType
{
    Created = 1,
    StatusChanged = 2,
    PriorityChanged = 3,
}

public sealed class TicketHistoryEntry : Entity
{
    public const int ValueMaxLength = 50;

    private TicketHistoryEntry()
    {
    }

    internal TicketHistoryEntry(
        Guid ticketId,
        int sequence,
        DateTimeOffset occurredAt,
        TicketChangeType changeType,
        string? fromValue,
        string toValue)
    {
        TicketId = ticketId;
        Sequence = sequence;
        OccurredAt = occurredAt;
        ChangeType = changeType;
        FromValue = fromValue;
        ToValue = toValue;
    }

    public Guid TicketId { get; private set; }

    /// <summary>1-based position within the ticket's history; orders entries with the same timestamp.</summary>
    public int Sequence { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public TicketChangeType ChangeType { get; private set; }

    public string? FromValue { get; private set; }

    public string ToValue { get; private set; } = null!;
}
