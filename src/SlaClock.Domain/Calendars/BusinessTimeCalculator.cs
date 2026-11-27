namespace SlaClock.Domain.Calendars;

/// <summary>
/// Business-time arithmetic over a <see cref="BusinessCalendar"/>. It is a plain class with no I/O:
/// it takes a snapshot of the calendar when constructed and works on UTC instants, converting to
/// the calendar's local time internally.
/// </summary>
/// <remarks>
/// Assumes opening hours do not span a daylight-saving transition (transitions happen at night in
/// practically every zone). Overnight shifts (closing before opening) are not supported.
/// </remarks>
public sealed class BusinessTimeCalculator
{
    // A guard against runaway loops. Business targets are capped well below this.
    private const int MaxDaysToScan = 366 * 25;

    private readonly TimeZoneInfo _timeZone;
    private readonly TimeOnly _opensAt;
    private readonly TimeOnly _closesAt;
    private readonly DaysOfWeek _workingDays;
    private readonly HashSet<DateOnly> _holidays;

    public BusinessTimeCalculator(BusinessCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        if (calendar.WorkingDays == DaysOfWeek.None)
        {
            throw new ArgumentException("The calendar has no working days.", nameof(calendar));
        }

        if (calendar.OpensAt >= calendar.ClosesAt)
        {
            throw new ArgumentException("The calendar must open before it closes.", nameof(calendar));
        }

        _timeZone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZoneId);
        _opensAt = calendar.OpensAt;
        _closesAt = calendar.ClosesAt;
        _workingDays = calendar.WorkingDays;
        _holidays = calendar.Holidays.Select(h => h.Date).ToHashSet();
    }

    public bool IsWorkingDay(DateOnly date) => _workingDays.Includes(date.DayOfWeek) && !_holidays.Contains(date);

    /// <summary>
    /// The instant at which <paramref name="duration"/> of business time has elapsed after
    /// <paramref name="start"/>. A start outside business hours begins counting at the next opening.
    /// A deadline that uses up a day exactly lands on that day's closing time, not on the next opening.
    /// </summary>
    public DateTimeOffset AddBusinessTime(DateTimeOffset start, TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        if (duration == TimeSpan.Zero)
        {
            return start;
        }

        var cursor = ToLocal(start);
        var remaining = duration;

        for (var scanned = 0; scanned < MaxDaysToScan; scanned++)
        {
            var day = DateOnly.FromDateTime(cursor);
            if (IsWorkingDay(day))
            {
                var open = day.ToDateTime(_opensAt);
                var close = day.ToDateTime(_closesAt);

                if (cursor < open)
                {
                    cursor = open;
                }

                if (cursor < close)
                {
                    var available = close - cursor;
                    if (remaining <= available)
                    {
                        return ToUtc(cursor + remaining);
                    }

                    remaining -= available;
                }
            }

            cursor = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        }

        throw new InvalidOperationException("Could not fit the duration into the business calendar.");
    }

    /// <summary>
    /// The latest instant from which <paramref name="duration"/> of business time ends exactly at
    /// <paramref name="end"/>. This is the inverse of <see cref="AddBusinessTime"/>.
    /// </summary>
    public DateTimeOffset SubtractBusinessTime(DateTimeOffset end, TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        if (duration == TimeSpan.Zero)
        {
            return end;
        }

        var cursor = ToLocal(end);
        var remaining = duration;

        for (var scanned = 0; scanned < MaxDaysToScan; scanned++)
        {
            // Midnight belongs to the day that just ended.
            var day = DateOnly.FromDateTime(cursor.AddTicks(-1));
            if (IsWorkingDay(day))
            {
                var open = day.ToDateTime(_opensAt);
                var close = day.ToDateTime(_closesAt);

                if (cursor > close)
                {
                    cursor = close;
                }

                if (cursor > open)
                {
                    var available = cursor - open;
                    if (remaining <= available)
                    {
                        return ToUtc(cursor - remaining);
                    }

                    remaining -= available;
                }
            }

            cursor = day.ToDateTime(TimeOnly.MinValue);
        }

        throw new InvalidOperationException("Could not fit the duration into the business calendar.");
    }

    /// <summary>
    /// Business time between two instants. Negative when <paramref name="to"/> is earlier than
    /// <paramref name="from"/>, e.g. how far past a deadline a ticket is.
    /// </summary>
    public TimeSpan BusinessTimeBetween(DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from)
        {
            return -BusinessTimeBetween(to, from);
        }

        var cursor = ToLocal(from);
        var end = ToLocal(to);
        var total = TimeSpan.Zero;

        while (cursor < end)
        {
            var day = DateOnly.FromDateTime(cursor);
            if (IsWorkingDay(day))
            {
                var segmentStart = Max(cursor, day.ToDateTime(_opensAt));
                var segmentEnd = Min(end, day.ToDateTime(_closesAt));
                if (segmentEnd > segmentStart)
                {
                    total += segmentEnd - segmentStart;
                }
            }

            cursor = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        }

        return total;
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private DateTime ToLocal(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, _timeZone).DateTime;

    private DateTimeOffset ToUtc(DateTime local)
    {
        var wallClock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        // GetUtcOffset does not throw for skipped or repeated local times (it uses the standard offset).
        return new DateTimeOffset(wallClock, _timeZone.GetUtcOffset(wallClock)).ToUniversalTime();
    }
}
