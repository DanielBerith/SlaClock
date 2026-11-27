using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Domain.Calendars;
using SlaClock.Domain.Common;

namespace SlaClock.Application.Calendars;

public sealed record HolidayDto(DateOnly Date, string? Name);

public sealed record BusinessCalendarRequest(
    string? Name,
    string? TimeZoneId,
    TimeOnly OpensAt,
    TimeOnly ClosesAt,
    IReadOnlyList<DayOfWeek>? WorkingDays,
    IReadOnlyList<HolidayDto>? Holidays);

public sealed record BusinessCalendarResponse(
    Guid Id,
    string Name,
    string TimeZoneId,
    TimeOnly OpensAt,
    TimeOnly ClosesAt,
    IReadOnlyList<DayOfWeek> WorkingDays,
    IReadOnlyList<HolidayDto> Holidays)
{
    internal static BusinessCalendarResponse From(BusinessCalendar calendar) => new(
        calendar.Id,
        calendar.Name,
        calendar.TimeZoneId,
        calendar.OpensAt,
        calendar.ClosesAt,
        calendar.WorkingDays.ToDayList(),
        calendar.Holidays.OrderBy(h => h.Date).Select(h => new HolidayDto(h.Date, h.Name)).ToList());
}

/// <summary>
/// Manages the system calendar. Changes apply to deadlines calculated from now on; deadlines that
/// tickets already have are not recalculated.
/// </summary>
public sealed class BusinessCalendarService(IBusinessCalendarRepository calendars, IUnitOfWork unitOfWork)
{
    public async Task<BusinessCalendarResponse> GetAsync(CancellationToken cancellationToken) =>
        BusinessCalendarResponse.From(await calendars.GetSystemCalendarAsync(cancellationToken));

    public async Task<Result<BusinessCalendarResponse>> UpdateAsync(BusinessCalendarRequest request, CancellationToken cancellationToken)
    {
        var calendar = await calendars.GetSystemCalendarAsync(cancellationToken);
        var updated = calendar.Update(
            request.Name ?? calendar.Name,
            request.TimeZoneId,
            request.OpensAt,
            request.ClosesAt,
            request.WorkingDays,
            request.Holidays?.Where(h => h is not null).Select(h => new HolidayDefinition(h.Date, h.Name)).ToList());

        if (updated.IsFailure)
        {
            return updated.Error;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return BusinessCalendarResponse.From(calendar);
    }

    public async Task<Result<BusinessCalendarResponse>> AddHolidayAsync(HolidayDto holiday, CancellationToken cancellationToken)
    {
        var calendar = await calendars.GetSystemCalendarAsync(cancellationToken);
        var added = calendar.AddHoliday(holiday.Date, holiday.Name);
        if (added.IsFailure)
        {
            return added.Error;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return BusinessCalendarResponse.From(calendar);
    }

    public async Task<Result> RemoveHolidayAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var calendar = await calendars.GetSystemCalendarAsync(cancellationToken);
        var removed = calendar.RemoveHoliday(date);
        if (removed.IsFailure)
        {
            return removed;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>
/// Decides which business calendar governs a ticket's clocks. Today every customer uses the system
/// calendar. Per-customer calendars and time zones plug in here.
/// </summary>
public sealed class SlaCalendarResolver(IBusinessCalendarRepository calendars)
{
    private BusinessTimeCalculator? _system;

    public Task<BusinessTimeCalculator> ForCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        SystemAsync(cancellationToken);

    public async Task<BusinessTimeCalculator> SystemAsync(CancellationToken cancellationToken) =>
        _system ??= new BusinessTimeCalculator(await calendars.GetSystemCalendarAsync(cancellationToken));
}
