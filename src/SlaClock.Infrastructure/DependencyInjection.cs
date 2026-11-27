using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SlaClock.Application.Abstractions.Events;
using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Sla;
using SlaClock.Domain.Tickets.Events;
using SlaClock.Infrastructure.BackgroundJobs;
using SlaClock.Infrastructure.Events;
using SlaClock.Infrastructure.Persistence;

namespace SlaClock.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "SlaClock";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Read the connection string when the context is created, so test hosts can override it.
        services.AddDbContext<SlaClockDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");
            options.UseSqlite(connectionString);
        });

        services.AddScoped<ISlaPolicyRepository, SlaPolicyRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<IBusinessCalendarRepository, BusinessCalendarRepository>();
        services.AddScoped<ITicketRepository, TicketRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<DatabaseInitializer>();

        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddScoped<IDomainEventHandler<TicketSlaAtRiskEvent>, SlaEventLogger>();
        services.AddScoped<IDomainEventHandler<TicketSlaBreachedEvent>, SlaEventLogger>();

        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddOptions<SlaMonitoringOptions>()
            .Bind(configuration.GetSection(SlaMonitoringOptions.SectionName))
            .Validate(o => o.IntervalSeconds > 0, "SlaMonitoring:IntervalSeconds must be positive.")
            .Validate(o => o.AtRiskThresholdMinutes >= 0, "SlaMonitoring:AtRiskThresholdMinutes cannot be negative.")
            .ValidateOnStart();
        services.AddHostedService<SlaMonitorWorker>();

        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>Applies migrations, ensures the system calendar exists and optionally seeds demo data.</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(cancellationToken);
    }
}
