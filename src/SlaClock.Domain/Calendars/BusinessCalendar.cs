using SlaClock.Domain.Common;

namespace SlaClock.Domain.Calendars;

/// <summary>
/// When the SLA clocks run: working days, daily opening hours and holidays, in one time zone.
/// There is a single system calendar for now. The type is an aggregate with its own identity so
/// that per-customer calendars can be added later without reshaping it.
/// </summary>
public sealed class BusinessCalendar : AggregateRoot
{
    public const int NameMaxLength = 100;
    public const int TimeZoneIdMaxLength = 100;
    public const int HolidayNameMaxLength = 100;
    public const string DefaultTimeZoneId = "UTC";

    /// <summary>Identity of the calendar that applies system-wide.</summary>
    public static readonly Guid SystemCalendarId = new("6c1c3f4e-2d4b-4a57-9a43-2f8e3c1d5b10");

    private readonly List<Holiday> _holidays = [];

    private BusinessCalendar()
    {
    }

    public string Name { get; private set; } = null!;

    /// <summary>IANA or Windows time zone id. Opening hours and holidays are local to this zone.</summary>
    public string TimeZoneId { get; private set; } = null!;

    public TimeOnly OpensAt { get; private set; }

    public TimeOnly ClosesAt { get; private set; }

    public DaysOfWeek WorkingDays { get; private set; }

    public IReadOnlyList<Holiday> Holidays => _holidays;

    /// <summary>Monday to Friday, 09:00 to 17:00 UTC, no holidays.</summary>
    public static BusinessCalendar CreateSystemDefault() => new()
    {
        Id = SystemCalendarId,
        Name = "Default",
        TimeZoneId = DefaultTimeZoneId,
        OpensAt = new TimeOnly(9, 0),
        ClosesAt = new TimeOnly(17, 0),
        WorkingDays = DaysOfWeek.Weekdays,
    };

    public static Result<BusinessCalendar> Create(
        string? name,
        string? timeZoneId,
        TimeOnly opensAt,
        TimeOnly closesAt,
        IReadOnlyCollection<DayOfWeek>? workingDays,
        IReadOnlyCollection<HolidayDefinition>? holidays)
    {
        var calendar = new BusinessCalendar();
        var result = calendar.Update(name, timeZoneId, opensAt, closesAt, workingDays, holidays);
        return result.IsSuccess ? calendar : result.Error;
    }

    /// <summary>
    /// Replaces the calendar's settings and holiday list. Deadlines already calculated for existing
    /// tickets are not recalculated.
    /// </summary>
    public Result Update(
        string? name,
        string? timeZoneId,
        TimeOnly opensAt,
        TimeOnly closesAt,
        IReadOnlyCollection<DayOfWeek>? workingDays,
        IReadOnlyCollection<HolidayDefinition>? holidays)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return BusinessCalendarErrors.NameRequired;
        }

        if (name.Trim().Length > NameMaxLength)
        {
            return BusinessCalendarErrors.NameTooLong;
        }

        if (string.IsNullOrWhiteSpace(timeZoneId)
            || timeZoneId.Trim().Length > TimeZoneIdMaxLength
            || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId.Trim(), out _))
        {
            return BusinessCalendarErrors.UnknownTimeZone(timeZoneId);
        }

        if (opensAt >= closesAt)
        {
            return BusinessCalendarErrors.InvalidOpeningHours;
        }

        if (workingDays is null || workingDays.Count == 0 || workingDays.Any(d => !Enum.IsDefined(d)))
        {
            return BusinessCalendarErrors.WorkingDaysRequired;
        }

        holidays ??= [];
        foreach (var holiday in holidays)
        {
            var nameCheck = ValidateHolidayName(holiday?.Name);
            if (nameCheck.IsFailure)
            {
                return nameCheck;
            }
        }

        var duplicate = holidays.GroupBy(h => h.Date).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return BusinessCalendarErrors.DuplicateHoliday(duplicate.Key);
        }

        Name = name.Trim();
        TimeZoneId = timeZoneId.Trim();
        OpensAt = opensAt;
        ClosesAt = closesAt;
        WorkingDays = workingDays.ToDaysOfWeek();
        SyncHolidays(holidays);
        return Result.Success();
    }

    public Result AddHoliday(DateOnly date, string? name)
    {
        var nameCheck = ValidateHolidayName(name);
        if (nameCheck.IsFailure)
        {
            return nameCheck;
        }

        if (_holidays.Any(h => h.Date == date))
        {
            return BusinessCalendarErrors.HolidayAlreadyExists(date);
        }

        _holidays.Add(new Holiday(date, name!.Trim()));
        return Result.Success();
    }

    public Result RemoveHoliday(DateOnly date)
    {
        var holiday = _holidays.SingleOrDefault(h => h.Date == date);
        if (holiday is null)
        {
            return BusinessCalendarErrors.HolidayNotFound(date);
        }

        _holidays.Remove(holiday);
        return Result.Success();
    }

    private static Result ValidateHolidayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return BusinessCalendarErrors.HolidayNameRequired;
        }

        return name.Trim().Length > HolidayNameMaxLength ? BusinessCalendarErrors.HolidayNameTooLong : Result.Success();
    }

    // Diff instead of clear-and-add, so an unchanged date keeps the same row.
    private void SyncHolidays(IReadOnlyCollection<HolidayDefinition> holidays)
    {
        var wanted = holidays.ToDictionary(h => h.Date, h => h.Name!.Trim());
        _holidays.RemoveAll(h => !wanted.ContainsKey(h.Date));

        foreach (var existing in _holidays)
        {
            existing.Rename(wanted[existing.Date]);
        }

        foreach (var (date, holidayName) in wanted)
        {
            if (_holidays.All(h => h.Date != date))
            {
                _holidays.Add(new Holiday(date, holidayName));
            }
        }
    }
}

public static class BusinessCalendarErrors
{
    public static readonly Error NameRequired =
        Error.Validation("BusinessCalendar.NameRequired", "A calendar name is required.");

    public static readonly Error NameTooLong =
        Error.Validation("BusinessCalendar.NameTooLong", $"The calendar name must be at most {BusinessCalendar.NameMaxLength} characters.");

    public static readonly Error InvalidOpeningHours =
        Error.Validation("BusinessCalendar.InvalidOpeningHours", "The opening time must be earlier than the closing time.");

    public static readonly Error WorkingDaysRequired =
        Error.Validation("BusinessCalendar.WorkingDaysRequired", "At least one valid working day is required.");

    public static readonly Error HolidayNameRequired =
        Error.Validation("BusinessCalendar.HolidayNameRequired", "Every holiday needs a name.");

    public static readonly Error HolidayNameTooLong =
        Error.Validation("BusinessCalendar.HolidayNameTooLong", $"Holiday names must be at most {BusinessCalendar.HolidayNameMaxLength} characters.");

    public static Error UnknownTimeZone(string? timeZoneId) =>
        Error.Validation("BusinessCalendar.UnknownTimeZone", $"'{timeZoneId}' is not a known time zone id.");

    public static Error DuplicateHoliday(DateOnly date) =>
        Error.Validation("BusinessCalendar.DuplicateHoliday", $"{date:yyyy-MM-dd} is listed more than once.");

    public static Error HolidayAlreadyExists(DateOnly date) =>
        Error.Conflict("BusinessCalendar.HolidayAlreadyExists", $"{date:yyyy-MM-dd} is already a holiday.");

    public static Error HolidayNotFound(DateOnly date) =>
        Error.NotFound("BusinessCalendar.HolidayNotFound", $"{date:yyyy-MM-dd} is not a holiday.");
}
