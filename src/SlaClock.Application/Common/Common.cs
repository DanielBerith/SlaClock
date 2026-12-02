using SlaClock.Domain.Common;

namespace SlaClock.Application.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public PagedResult<TOut> Map<TOut>(Func<T, TOut> map) => new(Items.Select(map).ToList(), Page, PageSize, TotalCount);
}

/// <summary>Another request changed the same data between this request's read and write.</summary>
public sealed class ConcurrencyConflictException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// A value that must be unique was saved twice, typically by two requests racing past the same
/// application-level check (for example two policies created with the same name at the same moment).
/// </summary>
public sealed class DuplicateDataException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public static class ApplicationErrors
{
    public static Error SlaPolicyNotFound(Guid id) =>
        Error.NotFound("SlaPolicy.NotFound", $"SLA policy '{id}' was not found.");

    public static Error SlaPolicyNameTaken(string name) =>
        Error.Conflict("SlaPolicy.NameTaken", $"An SLA policy named '{name}' already exists.");

    public static Error SlaPolicyReferenceNotFound(Guid id) =>
        Error.Validation("Customer.SlaPolicyNotFound", $"SLA policy '{id}' does not exist.");

    public static Error CustomerNotFound(Guid id) =>
        Error.NotFound("Customer.NotFound", $"Customer '{id}' was not found.");

    public static Error CustomerReferenceNotFound(Guid id) =>
        Error.Validation("Ticket.CustomerNotFound", $"Customer '{id}' does not exist.");

    public static Error TicketNotFound(Guid id) =>
        Error.NotFound("Ticket.NotFound", $"Ticket '{id}' was not found.");

    public static Error OutOfRange(string code, string parameter, int min, int max) =>
        Error.Validation(code, $"'{parameter}' must be between {min} and {max}.");
}
