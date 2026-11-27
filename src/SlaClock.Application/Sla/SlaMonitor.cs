using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Calendars;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.Application.Sla;

public sealed class SlaMonitoringOptions
{
    public const string SectionName = "SlaMonitoring";

    /// <summary>Runs the background monitor. Disable in tests or when another node runs it.</summary>
    public bool Enabled { get; set; } = true;

    public int IntervalSeconds { get; set; } = 60;

    /// <summary>A running clock with this many business minutes or fewer left raises an at-risk event.</summary>
    public int AtRiskThresholdMinutes { get; set; } = 30;
}

public sealed record SlaMonitorResult(int TicketsEvaluated, int BreachesDetected, int AtRiskDetected);

/// <summary>
/// One pass of the SLA monitor: flags clocks that have passed their deadline and warns about clocks
/// close to it. The domain events it raises are published after the changes are saved.
/// </summary>
public sealed class SlaMonitor(
    ITicketRepository tickets,
    SlaCalendarResolver calendars,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    IOptions<SlaMonitoringOptions> options,
    ILogger<SlaMonitor> logger)
{
    public async Task<SlaMonitorResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var calculator = await calendars.SystemAsync(cancellationToken);
        var threshold = TimeSpan.FromMinutes(options.Value.AtRiskThresholdMinutes);

        // Business time grows with wall-clock time, so "due within N business minutes" is the same as
        // "due on or before now + N business minutes". That turns into a plain date filter in the database.
        var horizon = calculator.AddBusinessTime(now, threshold);
        var candidates = await tickets.ListWithRunningClockDueByAsync(horizon, cancellationToken);

        foreach (var ticket in candidates)
        {
            ticket.EvaluateSla(calculator, now, threshold);
        }

        var events = candidates.SelectMany(t => t.DomainEvents).ToList();
        var breaches = events.OfType<TicketSlaBreachedEvent>().Count();
        var atRisk = events.OfType<TicketSlaAtRiskEvent>().Count();

        if (events.Count > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "SLA monitor evaluated {Count} tickets: {Breaches} breached, {AtRisk} at risk",
                candidates.Count,
                breaches,
                atRisk);
        }

        return new SlaMonitorResult(candidates.Count, breaches, atRisk);
    }
}
