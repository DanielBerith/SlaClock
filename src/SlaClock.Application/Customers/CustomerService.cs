using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Common;
using SlaClock.Domain.Common;
using SlaClock.Domain.Customers;

namespace SlaClock.Application.Customers;

public sealed record CustomerRequest(string? Name, Guid SlaPolicyId);

public sealed record CustomerResponse(Guid Id, string Name, Guid SlaPolicyId)
{
    internal static CustomerResponse From(Customer customer) => new(customer.Id, customer.Name, customer.SlaPolicyId);
}

public sealed class CustomerService(
    ICustomerRepository customers,
    ISlaPolicyRepository policies,
    IUnitOfWork unitOfWork)
{
    public async Task<IReadOnlyList<CustomerResponse>> ListAsync(CancellationToken cancellationToken) =>
        (await customers.ListAsync(cancellationToken)).Select(CustomerResponse.From).ToList();

    public async Task<Result<CustomerResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var customer = await customers.GetByIdAsync(id, cancellationToken);
        return customer is null ? ApplicationErrors.CustomerNotFound(id) : CustomerResponse.From(customer);
    }

    public async Task<Result<CustomerResponse>> CreateAsync(CustomerRequest request, CancellationToken cancellationToken)
    {
        var created = Customer.Create(request.Name, request.SlaPolicyId);
        if (created.IsFailure)
        {
            return created.Error;
        }

        if (!await policies.ExistsAsync(request.SlaPolicyId, cancellationToken))
        {
            return ApplicationErrors.SlaPolicyReferenceNotFound(request.SlaPolicyId);
        }

        customers.Add(created.Value);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return CustomerResponse.From(created.Value);
    }

    /// <summary>
    /// Updates the customer. A new SLA policy applies to tickets created afterwards; existing tickets
    /// keep the policy they were created under.
    /// </summary>
    public async Task<Result<CustomerResponse>> UpdateAsync(Guid id, CustomerRequest request, CancellationToken cancellationToken)
    {
        var customer = await customers.GetByIdAsync(id, cancellationToken);
        if (customer is null)
        {
            return ApplicationErrors.CustomerNotFound(id);
        }

        var updated = customer.Update(request.Name, request.SlaPolicyId);
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        if (!await policies.ExistsAsync(request.SlaPolicyId, cancellationToken))
        {
            return ApplicationErrors.SlaPolicyReferenceNotFound(request.SlaPolicyId);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return CustomerResponse.From(customer);
    }
}
