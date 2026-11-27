namespace SlaClock.Domain.Calendars;

[Flags]
public enum DaysOfWeek
{
    None = 0,
    Sunday = 1 << 0,
    Monday = 1 << 1,
    Tuesday = 1 << 2,
    Wednesday = 1 << 3,
    Thursday = 1 << 4,
    Friday = 1 << 5,
    Saturday = 1 << 6,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
}

public static class DaysOfWeekExtensions
{
    public static DaysOfWeek ToFlag(this DayOfWeek day) => (DaysOfWeek)(1 << (int)day);

    public static bool Includes(this DaysOfWeek days, DayOfWeek day) => (days & day.ToFlag()) != 0;

    public static DaysOfWeek ToDaysOfWeek(this IEnumerable<DayOfWeek> days) =>
        days.Aggregate(DaysOfWeek.None, (all, day) => all | day.ToFlag());

    /// <summary>The included days, Monday first.</summary>
    public static IReadOnlyList<DayOfWeek> ToDayList(this DaysOfWeek days) =>
        Enum.GetValues<DayOfWeek>()
            .Where(day => days.Includes(day))
            .OrderBy(d => d == DayOfWeek.Sunday ? 7 : (int)d)
            .ToList();
}
