using SlaClock.Application.Abstractions.Persistence;
using SlaClock.Application.Common;
using SlaClock.Domain.Common;
using SlaClock.Domain.Policies;

namespace SlaClock.Application.Policies;

public sealed record SlaTargetDto(Priority Priority, int FirstResponseMinutes, int ResolutionMinutes);

public sealed record SlaPolicyRequest(string? Name, string? Description, IReadOnlyList<SlaTargetDto>? Targets);

public sealed record SlaPolicyResponse(Guid Id, string Name, string? Description, IReadOnlyList<SlaTargetDto> Targets)
{
    internal static SlaPolicyResponse From(SlaPolicy policy) => new(
        policy.Id,
        policy.Name,
        policy.Description,
        policy.Targets
            .OrderBy(t => t.Priority)
            .Select(t => new SlaTargetDto(t.Priority, t.FirstResponseMinutes, t.ResolutionMinutes))
            .ToList());
}

public sealed class SlaPolicyService(ISlaPolicyRepository policies, IUnitOfWork unitOfWork)
{
    public async Task<IReadOnlyList<SlaPolicyResponse>> ListAsync(CancellationToken cancellationToken) =>
        (await policies.ListAsync(cancellationToken)).Select(SlaPolicyResponse.From).ToList();

    public async Task<Result<SlaPolicyResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var policy = await policies.GetByIdAsync(id, cancellationToken);
        return policy is null ? ApplicationErrors.SlaPolicyNotFound(id) : SlaPolicyResponse.From(policy);
    }

    public async Task<Result<SlaPolicyResponse>> CreateAsync(SlaPolicyRequest request, CancellationToken cancellationToken)
    {
        var created = SlaPolicy.Create(request.Name, request.Description, ToDefinitions(request.Targets));
        if (created.IsFailure)
        {
            return created.Error;
        }

        var policy = created.Value;
        if (await policies.NameExistsAsync(policy.Name, excludingId: null, cancellationToken))
        {
            return ApplicationErrors.SlaPolicyNameTaken(policy.Name);
        }

        policies.Add(policy);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return SlaPolicyResponse.From(policy);
    }

    public async Task<Result<SlaPolicyResponse>> UpdateAsync(Guid id, SlaPolicyRequest request, CancellationToken cancellationToken)
    {
        var policy = await policies.GetByIdAsync(id, cancellationToken);
        if (policy is null)
        {
            return ApplicationErrors.SlaPolicyNotFound(id);
        }

        var updated = policy.Update(request.Name, request.Description, ToDefinitions(request.Targets));
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        if (await policies.NameExistsAsync(policy.Name, excludingId: id, cancellationToken))
        {
            return ApplicationErrors.SlaPolicyNameTaken(policy.Name);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return SlaPolicyResponse.From(policy);
    }

    // Null entries are dropped; the domain then reports the missing priority.
    private static List<SlaTargetDefinition>? ToDefinitions(IReadOnlyList<SlaTargetDto>? targets) =>
        targets?
            .Where(t => t is not null)
            .Select(t => new SlaTargetDefinition(t.Priority, t.FirstResponseMinutes, t.ResolutionMinutes))
            .ToList();
}
