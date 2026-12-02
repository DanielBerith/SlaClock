using SlaClock.Domain.Calendars;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Tickets;

public sealed class TicketCreationTests
{
    private readonly BusinessTimeCalculator _calculator = Calculator();
    private readonly SlaPolicy _policy = StandardPolicy();
    private readonly Customer _customer;

    public TicketCreationTests() => _customer = CustomerOn(_policy);

    [Theory]
    [InlineData(Priority.Low, "2026-03-02T17:00Z", "2026-03-06T17:00Z")]
    [InlineData(Priority.Medium, "2026-03-02T13:00Z", "2026-03-04T17:00Z")]
    [InlineData(Priority.High, "2026-03-02T11:00Z", "2026-03-03T17:00Z")]
    [InlineData(Priority.Critical, "2026-03-02T10:00Z", "2026-03-02T17:00Z")]
    public void Deadlines_come_from_the_policy_target_for_the_priority(Priority priority, string responseDue, string resolutionDue)
    {
        var ticket = Create(priority: priority);

        Assert.Equal(At(responseDue), ticket.FirstResponse.DueAt);
        Assert.Equal(At(resolutionDue), ticket.Resolution.DueAt);
    }

    [Fact]
    public void A_new_ticket_records_its_creation_and_starts_both_clocks()
    {
        var created = At("2026-03-02T09:00Z");

        var ticket = Create(createdAt: created);

        Assert.Equal(TicketStatus.New, ticket.Status);
        Assert.True(ticket.IsOpen);
        Assert.False(ticket.IsBreached);
        Assert.Equal(created, ticket.CreatedAt);
        Assert.Equal(created, ticket.UpdatedAt);
        Assert.Equal(created, ticket.FirstResponse.StartedAt);
        Assert.Equal(created, ticket.Resolution.StartedAt);
        Assert.True(ticket.FirstResponse.IsRunning);
        Assert.True(ticket.Resolution.IsRunning);
        Assert.Equal(_customer.Id, ticket.CustomerId);
        Assert.Equal(_policy.Id, ticket.SlaPolicyId);
        var entry = Assert.Single(ticket.History);
        Assert.Equal((1, TicketChangeType.Created, created), (entry.Sequence, entry.ChangeType, entry.OccurredAt));
        Assert.Equal(ticket.Id, entry.TicketId);
        Assert.Empty(ticket.DomainEvents);
    }

    [Fact]
    public void A_new_ticket_can_move_to_in_progress_waiting_or_resolved()
    {
        Assert.Equal(
            new[] { TicketStatus.InProgress, TicketStatus.WaitingOnCustomer, TicketStatus.Resolved },
            Create().AllowedTransitions);
    }

    [Fact]
    public void Title_and_description_are_trimmed_and_a_blank_description_becomes_null()
    {
        var described = Ticket.Create(_customer, _policy, "  Login fails  ", "  Since 09:00  ", Priority.High, _calculator, At("2026-03-02T09:00Z")).Value;
        var blank = Ticket.Create(_customer, _policy, "Login fails", "   ", Priority.High, _calculator, At("2026-03-02T09:00Z")).Value;

        Assert.Equal("Login fails", described.Title);
        Assert.Equal("Since 09:00", described.Description);
        Assert.Null(blank.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_title_is_required(string? title)
    {
        var result = Ticket.Create(_customer, _policy, title, null, Priority.High, _calculator, At("2026-03-02T09:00Z"));

        Assert.Equal(TicketErrors.TitleRequired, result.Error);
    }

    [Fact]
    public void Title_and_description_lengths_are_limited()
    {
        var now = At("2026-03-02T09:00Z");

        Assert.Equal(
            TicketErrors.TitleTooLong,
            Ticket.Create(_customer, _policy, new string('t', Ticket.TitleMaxLength + 1), null, Priority.High, _calculator, now).Error);
        Assert.Equal(
            TicketErrors.DescriptionTooLong,
            Ticket.Create(_customer, _policy, "Title", new string('d', Ticket.DescriptionMaxLength + 1), Priority.High, _calculator, now).Error);
        Assert.True(
            Ticket.Create(_customer, _policy, new string('t', Ticket.TitleMaxLength), new string('d', Ticket.DescriptionMaxLength), Priority.High, _calculator, now).IsSuccess);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(-1)]
    public void An_undefined_priority_is_rejected(int priority)
    {
        var result = Ticket.Create(_customer, _policy, "Title", null, (Priority)priority, _calculator, At("2026-03-02T09:00Z"));

        Assert.Equal(TicketErrors.InvalidPriority, result.Error);
    }

    [Fact]
    public void The_policy_must_be_the_customers_policy()
    {
        var otherPolicy = StandardPolicy();

        Assert.Throws<ArgumentException>(() =>
            Ticket.Create(_customer, otherPolicy, "Title", null, Priority.High, _calculator, At("2026-03-02T09:00Z")));
    }

    [Fact]
    public void Missing_collaborators_are_programming_errors()
    {
        var now = At("2026-03-02T09:00Z");

        Assert.Throws<ArgumentNullException>(() => Ticket.Create(null!, _policy, "T", null, Priority.High, _calculator, now));
        Assert.Throws<ArgumentNullException>(() => Ticket.Create(_customer, null!, "T", null, Priority.High, _calculator, now));
        Assert.Throws<ArgumentNullException>(() => Ticket.Create(_customer, _policy, "T", null, Priority.High, null!, now));
    }

    [Fact]
    public void A_ticket_logged_on_a_friday_evening_gets_monday_deadlines()
    {
        var ticket = Create(priority: Priority.Critical, createdAt: At("2026-03-06T19:45Z"));

        Assert.Equal(At("2026-03-09T10:00Z"), ticket.FirstResponse.DueAt);
        Assert.Equal(At("2026-03-09T17:00Z"), ticket.Resolution.DueAt);
    }

    private Ticket Create(Priority priority = Priority.High, DateTimeOffset? createdAt = null) =>
        Ticket.Create(_customer, _policy, "Checkout fails", null, priority, _calculator, createdAt ?? At("2026-03-02T09:00Z")).Value;
}
