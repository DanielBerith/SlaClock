namespace SlaClock.Domain.Common;

public static class TimeSpanExtensions
{
    /// <summary>
    /// Whole minutes, rounded down. 59.9 minutes left reports as 59; 30 seconds overdue reports as -1.
    /// </summary>
    public static int ToWholeMinutes(this TimeSpan value) => (int)Math.Floor(value.TotalMinutes);
}
