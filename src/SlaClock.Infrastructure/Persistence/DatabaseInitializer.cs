using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SlaClock.Domain.Calendars;
using SlaClock.Infrastructure.Persistence.Seed;

namespace SlaClock.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public bool ApplyMigrationsOnStartup { get; set; } = true;

    /// <summary>Seeds demo policies, customers and tickets when the database has no policies yet.</summary>
    public bool SeedDemoData { get; set; }
}

public sealed class DatabaseInitializer(
    SlaClockDbContext db,
    IOptions<DatabaseOptions> options,
    TimeProvider timeProvider,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (options.Value.ApplyMigrationsOnStartup)
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        // The system calendar is required reference data, not demo data.
        if (!await db.BusinessCalendars.AnyAsync(c => c.Id == BusinessCalendar.SystemCalendarId, cancellationToken))
        {
            db.BusinessCalendars.Add(BusinessCalendar.CreateSystemDefault());
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Created the system business calendar (Mon-Fri 09:00-17:00 UTC)");
        }

        if (options.Value.SeedDemoData && !await db.SlaPolicies.AnyAsync(cancellationToken))
        {
            await new DemoDataSeeder(db, timeProvider.GetUtcNow()).SeedAsync(cancellationToken);
            logger.LogInformation("Seeded demo data");
        }
    }
}
