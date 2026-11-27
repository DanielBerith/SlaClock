using SlaClock.Domain.Common;

namespace SlaClock.Domain.Customers;

public sealed class Customer : AggregateRoot
{
    public const int NameMaxLength = 200;

    private Customer()
    {
    }

    public string Name { get; private set; } = null!;

    /// <summary>The SLA policy (contract) that governs this customer's tickets.</summary>
    public Guid SlaPolicyId { get; private set; }

    public static Result<Customer> Create(string? name, Guid slaPolicyId)
    {
        var validation = Validate(name, slaPolicyId);
        if (validation.IsFailure)
        {
            return validation.Error;
        }

        return new Customer { Name = name!.Trim(), SlaPolicyId = slaPolicyId };
    }

    public Result Update(string? name, Guid slaPolicyId)
    {
        var validation = Validate(name, slaPolicyId);
        if (validation.IsFailure)
        {
            return validation;
        }

        Name = name!.Trim();
        SlaPolicyId = slaPolicyId;
        return Result.Success();
    }

    private static Result Validate(string? name, Guid slaPolicyId)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return CustomerErrors.NameRequired;
        }

        if (name.Trim().Length > NameMaxLength)
        {
            return CustomerErrors.NameTooLong;
        }

        return slaPolicyId == Guid.Empty ? CustomerErrors.SlaPolicyRequired : Result.Success();
    }
}

public static class CustomerErrors
{
    public static readonly Error NameRequired =
        Error.Validation("Customer.NameRequired", "A customer name is required.");

    public static readonly Error NameTooLong =
        Error.Validation("Customer.NameTooLong", $"The customer name must be at most {Customer.NameMaxLength} characters.");

    public static readonly Error SlaPolicyRequired =
        Error.Validation("Customer.SlaPolicyRequired", "A customer must be linked to an SLA policy.");
}
