using SlaClock.Domain.Common;

namespace SlaClock.Domain.Policies;

/// <summary>
/// A contract's service levels: one first-response and one resolution target for every priority.
/// </summary>
public sealed class SlaPolicy : AggregateRoot
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    /// <summary>Upper bound for any target (one year of minutes), to keep calculations bounded.</summary>
    public const int MaxTargetMinutes = 525_600;

    private readonly List<SlaTarget> _targets = [];

    private SlaPolicy()
    {
    }

    public string Name { get; private set; } = null!;

    public string? Description { get; private set; }

    public IReadOnlyList<SlaTarget> Targets => _targets;

    public static Result<SlaPolicy> Create(
        string? name,
        string? description,
        IReadOnlyCollection<SlaTargetDefinition>? targets)
    {
        var validation = Validate(name, description, targets);
        if (validation.IsFailure)
        {
            return validation.Error;
        }

        var policy = new SlaPolicy
        {
            Name = name!.Trim(),
            Description = Normalize(description),
        };

        foreach (var target in targets!.OrderBy(t => t.Priority))
        {
            policy._targets.Add(new SlaTarget(target.Priority, target.FirstResponseMinutes, target.ResolutionMinutes));
        }

        return policy;
    }

    /// <summary>
    /// Changes the policy. Existing tickets keep the deadlines they already have; new targets apply to
    /// tickets created afterwards and to tickets whose priority changes.
    /// </summary>
    public Result Update(string? name, string? description, IReadOnlyCollection<SlaTargetDefinition>? targets)
    {
        var validation = Validate(name, description, targets);
        if (validation.IsFailure)
        {
            return validation;
        }

        Name = name!.Trim();
        Description = Normalize(description);
        foreach (var target in targets!)
        {
            _targets.Single(t => t.Priority == target.Priority)
                .Update(target.FirstResponseMinutes, target.ResolutionMinutes);
        }

        return Result.Success();
    }

    public SlaTarget TargetFor(Priority priority) =>
        _targets.SingleOrDefault(t => t.Priority == priority)
        ?? throw new InvalidOperationException($"SLA policy '{Name}' has no target for priority {priority}.");

    private static Result Validate(string? name, string? description, IReadOnlyCollection<SlaTargetDefinition>? targets)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return SlaPolicyErrors.NameRequired;
        }

        if (name.Trim().Length > NameMaxLength)
        {
            return SlaPolicyErrors.NameTooLong;
        }

        if (description?.Trim().Length > DescriptionMaxLength)
        {
            return SlaPolicyErrors.DescriptionTooLong;
        }

        var priorities = Enum.GetValues<Priority>();
        if (targets is null
            || targets.Count != priorities.Length
            || priorities.Any(p => targets.Count(t => t.Priority == p) != 1))
        {
            return SlaPolicyErrors.OneTargetPerPriority;
        }

        foreach (var target in targets)
        {
            if (target.FirstResponseMinutes is <= 0 or > MaxTargetMinutes
                || target.ResolutionMinutes is <= 0 or > MaxTargetMinutes)
            {
                return SlaPolicyErrors.TargetOutOfRange(target.Priority);
            }

            if (target.ResolutionMinutes < target.FirstResponseMinutes)
            {
                return SlaPolicyErrors.ResolutionShorterThanResponse(target.Priority);
            }
        }

        return Result.Success();
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public static class SlaPolicyErrors
{
    public static readonly Error NameRequired =
        Error.Validation("SlaPolicy.NameRequired", "A policy name is required.");

    public static readonly Error NameTooLong =
        Error.Validation("SlaPolicy.NameTooLong", $"The policy name must be at most {SlaPolicy.NameMaxLength} characters.");

    public static readonly Error DescriptionTooLong =
        Error.Validation("SlaPolicy.DescriptionTooLong", $"The description must be at most {SlaPolicy.DescriptionMaxLength} characters.");

    public static readonly Error OneTargetPerPriority =
        Error.Validation(
            "SlaPolicy.OneTargetPerPriority",
            $"A policy needs exactly one target for each priority: {string.Join(", ", Enum.GetNames<Priority>())}.");

    public static Error TargetOutOfRange(Priority priority) =>
        Error.Validation(
            "SlaPolicy.TargetOutOfRange",
            $"{priority} targets must be between 1 and {SlaPolicy.MaxTargetMinutes} business minutes.");

    public static Error ResolutionShorterThanResponse(Priority priority) =>
        Error.Validation(
            "SlaPolicy.ResolutionShorterThanResponse",
            $"The {priority} resolution target cannot be shorter than its first-response target.");
}
