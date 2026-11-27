namespace SlaClock.Domain.Calendars;

/// <summary>A whole day on which the SLA clocks do not run.</summary>
public sealed class Holiday
{
    private Holiday()
    {
    }

    internal Holiday(DateOnly date, string name)
    {
        Date = date;
        Name = name;
    }

    public DateOnly Date { get; private set; }

    public string Name { get; private set; } = null!;

    internal void Rename(string name) => Name = name;
}

/// <summary>Input used to set a calendar's holidays.</summary>
public sealed record HolidayDefinition(DateOnly Date, string? Name);
