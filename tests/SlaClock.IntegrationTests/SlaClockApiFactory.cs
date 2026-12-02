using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using SlaClock.Application.Abstractions.Events;
using SlaClock.Domain.Common;
using SlaClock.Domain.Tickets.Events;

namespace SlaClock.IntegrationTests;

/// <summary>
/// Hosts the real API in memory against its own SQLite file (created by the real migrations) and a
/// controllable clock. The background monitor is switched off so tests are deterministic, and every
/// published domain event is captured in <see cref="Events"/>.
/// </summary>
public sealed class SlaClockApiFactory(bool seedDemoData = false, Action<IServiceCollection>? configureServices = null)
    : WebApplicationFactory<Program>
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"slaclock-tests-{Guid.NewGuid():N}.db");

    /// <summary>Monday 2 March 2026, 08:00 UTC: an hour before the default calendar opens.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.Parse("2026-03-02T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    public EventRecorder Events { get; } = new();

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (File.Exists(_databasePath))
        {
            File.Delete(_databasePath);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SlaClock", $"Data Source={_databasePath};Pooling=False");
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Database:SeedDemoData", seedDemoData ? "true" : "false");
        builder.UseSetting("SlaMonitoring:Enabled", "false");
        builder.UseSetting("SlaMonitoring:AtRiskThresholdMinutes", "30");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            // Extra registrations first, so the recorder runs after any handler a test adds.
            configureServices?.Invoke(services);
            services.AddSingleton(Events);
            services.AddScoped<IDomainEventHandler<TicketSlaAtRiskEvent>, RecordingEventHandler>();
            services.AddScoped<IDomainEventHandler<TicketSlaBreachedEvent>, RecordingEventHandler>();
        });
    }
}

/// <summary>Domain events published by the API, in publication order.</summary>
public sealed class EventRecorder
{
    private readonly ConcurrentQueue<IDomainEvent> _events = new();

    public IReadOnlyList<IDomainEvent> All => [.. _events];

    public IReadOnlyList<T> Of<T>()
        where T : IDomainEvent => _events.OfType<T>().ToList();

    public void Record(IDomainEvent domainEvent) => _events.Enqueue(domainEvent);
}

internal sealed class RecordingEventHandler(EventRecorder recorder)
    : IDomainEventHandler<TicketSlaAtRiskEvent>, IDomainEventHandler<TicketSlaBreachedEvent>
{
    public Task HandleAsync(TicketSlaAtRiskEvent domainEvent, CancellationToken cancellationToken)
    {
        recorder.Record(domainEvent);
        return Task.CompletedTask;
    }

    public Task HandleAsync(TicketSlaBreachedEvent domainEvent, CancellationToken cancellationToken)
    {
        recorder.Record(domainEvent);
        return Task.CompletedTask;
    }
}

internal static class HttpClientJsonExtensions
{
    public static async Task<T> ReadAsync<T>(this Task<HttpResponseMessage> request, CancellationToken cancellationToken)
    {
        using var response = await request;
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            Assert.Fail($"{(int)response.StatusCode} {response.StatusCode}: {body}");
        }

        return (await response.Content.ReadFromJsonAsync<T>(SlaClockApiFactory.Json, cancellationToken))!;
    }
}
