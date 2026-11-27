using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlaClock.Application.Common;
using SlaClock.Application.Sla;

namespace SlaClock.Infrastructure.BackgroundJobs;

/// <summary>
/// Runs <see cref="SlaMonitor"/> once at startup and then on a fixed interval (every minute by default).
/// Failed runs are logged and retried on the next tick.
/// </summary>
internal sealed class SlaMonitorWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<SlaMonitoringOptions> options,
    ILogger<SlaMonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("SLA monitor is disabled");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.IntervalSeconds), timeProvider);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SlaMonitor>().RunAsync(stoppingToken);
        }
        catch (ConcurrencyConflictException)
        {
            logger.LogInformation("SLA monitor skipped a run: a ticket was updated concurrently; retrying next tick");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "SLA monitor run failed; retrying next tick");
        }
    }
}
