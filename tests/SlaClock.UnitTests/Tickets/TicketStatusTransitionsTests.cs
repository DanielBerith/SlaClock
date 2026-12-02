using SlaClock.Domain.Tickets;

namespace SlaClock.UnitTests.Tickets;

public sealed class TicketStatusTransitionsTests
{
    // The agreed workflow, written out independently of the implementation's table.
    private static readonly HashSet<(TicketStatus From, TicketStatus To)> Expected =
    [
        (TicketStatus.New, TicketStatus.InProgress),
        (TicketStatus.New, TicketStatus.WaitingOnCustomer),
        (TicketStatus.New, TicketStatus.Resolved),
        (TicketStatus.InProgress, TicketStatus.WaitingOnCustomer),
        (TicketStatus.InProgress, TicketStatus.Resolved),
        (TicketStatus.WaitingOnCustomer, TicketStatus.InProgress),
        (TicketStatus.WaitingOnCustomer, TicketStatus.Resolved),
        (TicketStatus.Resolved, TicketStatus.Closed),
    ];

    public static TheoryData<TicketStatus, TicketStatus> AllPairs()
    {
        var data = new TheoryData<TicketStatus, TicketStatus>();
        foreach (var from in Enum.GetValues<TicketStatus>())
        {
            foreach (var to in Enum.GetValues<TicketStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_status_pair_follows_the_agreed_workflow(TicketStatus from, TicketStatus to)
    {
        Assert.Equal(Expected.Contains((from, to)), TicketStatusTransitions.IsAllowed(from, to));
    }

    [Fact]
    public void Allowed_targets_agree_with_IsAllowed()
    {
        foreach (var from in Enum.GetValues<TicketStatus>())
        {
            var expected = Expected.Where(p => p.From == from).Select(p => p.To).Order();

            Assert.Equal(expected, TicketStatusTransitions.AllowedFrom(from).Order());
        }
    }

    [Fact]
    public void Closed_is_terminal()
    {
        Assert.Empty(TicketStatusTransitions.AllowedFrom(TicketStatus.Closed));
    }

    [Fact]
    public void Undefined_statuses_have_no_transitions()
    {
        Assert.Empty(TicketStatusTransitions.AllowedFrom((TicketStatus)42));
        Assert.False(TicketStatusTransitions.IsAllowed((TicketStatus)42, TicketStatus.Closed));
        Assert.False(TicketStatusTransitions.IsAllowed(TicketStatus.New, (TicketStatus)42));
    }

    [Fact]
    public void No_status_can_return_to_new()
    {
        Assert.All(Enum.GetValues<TicketStatus>(), from => Assert.False(TicketStatusTransitions.IsAllowed(from, TicketStatus.New)));
    }
}
