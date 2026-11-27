using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Customers;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.Infrastructure.Persistence;

public sealed class SlaClockDbContext(DbContextOptions<SlaClockDbContext> options) : DbContext(options)
{
    internal const string TicketVersionProperty = "Version";

    public DbSet<SlaPolicy> SlaPolicies => Set<SlaPolicy>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<BusinessCalendar> BusinessCalendars => Set<BusinessCalendar>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<TicketHistoryEntry> TicketHistory => Set<TicketHistoryEntry>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTicketVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTicketVersions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SlaClockDbContext).Assembly);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite cannot compare or sort DateTimeOffset columns. Every instant here is UTC, so store a
        // UTC DateTime, which SQLite compares correctly as ISO-8601 text.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();

        // Enums as readable strings.
        configurationBuilder.Properties<Priority>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<TicketStatus>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<TicketChangeType>().HaveConversion<string>().HaveMaxLength(30);
    }

    // Optimistic concurrency on tickets: the API and the SLA monitor can update the same ticket at once.
    // The version changes whenever the ticket row or one of its owned clocks changes.
    private void StampTicketVersions()
    {
        foreach (var entry in ChangeTracker.Entries<Ticket>())
        {
            var ownedChanged = entry.References.Any(r => r.TargetEntry is { State: EntityState.Added or EntityState.Modified });
            if (entry.State is EntityState.Added or EntityState.Modified || ownedChanged)
            {
                entry.Property(TicketVersionProperty).CurrentValue = Guid.NewGuid();
            }
        }
    }
}

internal sealed class UtcDateTimeOffsetConverter()
    : ValueConverter<DateTimeOffset, DateTime>(
        value => value.UtcDateTime,
        value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));
