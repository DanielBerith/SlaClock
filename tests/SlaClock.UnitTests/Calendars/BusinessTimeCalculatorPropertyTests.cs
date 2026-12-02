using SlaClock.Domain.Calendars;
using static SlaClock.UnitTests.TestData;

namespace SlaClock.UnitTests.Calendars;

/// <summary>
/// Checks algebraic properties of the calculator over a grid of start times (every 20 minutes for
/// eleven days, covering weekends, a holiday, opening and closing edges) and durations around day
/// boundaries. Ticket clocks rely on these properties: additivity in particular is what makes
/// "created + target + paused time" give the same deadline as pausing and resuming step by step.
/// </summary>
public sealed class BusinessTimeCalculatorPropertyTests
{
    private static readonly int[] DurationsInMinutes = [1, 30, 59, 60, 61, 479, 480, 481, 960, 1441, 2400];

    private readonly BusinessTimeCalculator _calculator = Calculator("2026-03-04");

    [Fact]
    public void Business_time_between_start_and_deadline_equals_the_target()
    {
        foreach (var start in StartTimes())
        {
            foreach (var minutes in DurationsInMinutes)
            {
                var duration = TimeSpan.FromMinutes(minutes);
                var due = _calculator.AddBusinessTime(start, duration);

                Assert.True(
                    _calculator.BusinessTimeBetween(start, due) == duration,
                    $"Start {start:u} + {minutes} min -> {due:u}, but only {_calculator.BusinessTimeBetween(start, due)} of business time between them.");
            }
        }
    }

    [Fact]
    public void Deadlines_fall_inside_opening_hours_on_working_days()
    {
        foreach (var start in StartTimes())
        {
            foreach (var minutes in DurationsInMinutes)
            {
                var due = _calculator.AddBusinessTime(start, TimeSpan.FromMinutes(minutes));
                var day = DateOnly.FromDateTime(due.UtcDateTime);
                var time = TimeOnly.FromDateTime(due.UtcDateTime);

                Assert.True(_calculator.IsWorkingDay(day), $"{start:u} + {minutes} min landed on non-working day {day}.");
                Assert.True(time > new TimeOnly(9, 0) && time <= new TimeOnly(17, 0), $"{start:u} + {minutes} min landed at {time}.");
            }
        }
    }

    [Fact]
    public void Longer_targets_never_produce_earlier_deadlines()
    {
        foreach (var start in StartTimes())
        {
            var previous = DateTimeOffset.MinValue;
            foreach (var minutes in DurationsInMinutes)
            {
                var due = _calculator.AddBusinessTime(start, TimeSpan.FromMinutes(minutes));

                Assert.True(due > previous, $"{start:u}: {minutes} min gave {due:u}, not after {previous:u}.");
                previous = due;
            }
        }
    }

    [Fact]
    public void Adding_in_two_steps_equals_adding_the_total()
    {
        int[] steps = [1, 45, 120, 479, 480, 481, 1000];
        foreach (var start in StartTimes())
        {
            foreach (var first in steps)
            {
                foreach (var second in steps)
                {
                    var stepwise = _calculator.AddBusinessTime(
                        _calculator.AddBusinessTime(start, TimeSpan.FromMinutes(first)),
                        TimeSpan.FromMinutes(second));
                    var direct = _calculator.AddBusinessTime(start, TimeSpan.FromMinutes(first + second));

                    Assert.True(stepwise == direct, $"{start:u}: +{first} then +{second} = {stepwise:u}, but +{first + second} = {direct:u}.");
                }
            }
        }
    }

    [Fact]
    public void Subtracting_from_a_deadline_returns_to_the_effective_start()
    {
        foreach (var start in StartTimes())
        {
            foreach (var minutes in DurationsInMinutes)
            {
                var duration = TimeSpan.FromMinutes(minutes);
                var due = _calculator.AddBusinessTime(start, duration);
                var back = _calculator.SubtractBusinessTime(due, duration);

                // A start outside business hours effectively begins at the next opening, so going
                // back lands there: no business time lies between the original and recovered start.
                Assert.True(back >= start, $"{start:u} + {minutes} - {minutes} = {back:u}, before the start.");
                Assert.True(_calculator.BusinessTimeBetween(start, back) == TimeSpan.Zero, $"{start:u}: recovered {back:u}.");
                Assert.True(_calculator.BusinessTimeBetween(back, due) == duration, $"{start:u}: {back:u} -> {due:u}.");
            }
        }
    }

    [Fact]
    public void Business_time_between_is_additive_and_antisymmetric()
    {
        var starts = StartTimes().ToList();
        for (var i = 0; i + 40 < starts.Count; i += 7)
        {
            var a = starts[i];
            var b = starts[i + 17];
            var c = starts[i + 40];

            Assert.Equal(_calculator.BusinessTimeBetween(a, c), _calculator.BusinessTimeBetween(a, b) + _calculator.BusinessTimeBetween(b, c));
            Assert.Equal(-_calculator.BusinessTimeBetween(a, c), _calculator.BusinessTimeBetween(c, a));
        }
    }

    [Fact]
    public void Business_time_never_exceeds_wall_clock_time()
    {
        foreach (var start in StartTimes())
        {
            var end = start.AddHours(30);

            Assert.True(_calculator.BusinessTimeBetween(start, end) <= end - start);
        }
    }

    [Fact]
    public void Additivity_also_holds_in_a_zone_with_a_daylight_saving_change()
    {
        // New York moves to daylight time on Sunday 8 March 2026.
        var calculator = new BusinessTimeCalculator(Calendar("America/New_York"));
        int[] steps = [30, 240, 480, 600];

        foreach (var start in StartTimes())
        {
            foreach (var first in steps)
            {
                foreach (var second in steps)
                {
                    var stepwise = calculator.AddBusinessTime(calculator.AddBusinessTime(start, TimeSpan.FromMinutes(first)), TimeSpan.FromMinutes(second));
                    var direct = calculator.AddBusinessTime(start, TimeSpan.FromMinutes(first + second));

                    Assert.True(stepwise == direct, $"{start:u}: +{first} then +{second} = {stepwise:u}, but +{first + second} = {direct:u}.");
                    Assert.True(calculator.BusinessTimeBetween(start, direct) == TimeSpan.FromMinutes(first + second), $"{start:u} + {first + second}.");
                }
            }
        }
    }

    // Friday 27 February to Tuesday 10 March 2026, every 20 minutes, including exact 09:00 and 17:00.
    private static IEnumerable<DateTimeOffset> StartTimes()
    {
        var start = At("2026-02-27T00:00Z");
        var end = At("2026-03-10T00:00Z");
        for (var instant = start; instant < end; instant = instant.AddMinutes(20))
        {
            yield return instant;
        }
    }
}
