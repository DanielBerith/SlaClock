using SlaClock.Domain.Policies;

namespace SlaClock.UnitTests.Policies;

public sealed class SlaPolicyTests
{
    [Fact]
    public void Create_trims_text_and_orders_targets_by_priority()
    {
        var result = SlaPolicy.Create("  Gold  ", "  Premium support  ", ValidTargets().AsEnumerable().Reverse().ToList());

        Assert.True(result.IsSuccess);
        Assert.Equal("Gold", result.Value.Name);
        Assert.Equal("Premium support", result.Value.Description);
        Assert.Equal(
            new[] { Priority.Low, Priority.Medium, Priority.High, Priority.Critical },
            result.Value.Targets.Select(t => t.Priority));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_description_is_stored_as_null(string? description)
    {
        var policy = SlaPolicy.Create("Gold", description, ValidTargets()).Value;

        Assert.Null(policy.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_is_required(string? name)
    {
        var result = SlaPolicy.Create(name, null, ValidTargets());

        Assert.Equal(SlaPolicyErrors.NameRequired, result.Error);
    }

    [Fact]
    public void Name_at_the_length_limit_is_accepted_and_one_more_character_is_rejected()
    {
        Assert.True(SlaPolicy.Create(new string('x', SlaPolicy.NameMaxLength), null, ValidTargets()).IsSuccess);

        var tooLong = SlaPolicy.Create(new string('x', SlaPolicy.NameMaxLength + 1), null, ValidTargets());

        Assert.Equal(SlaPolicyErrors.NameTooLong, tooLong.Error);
    }

    [Fact]
    public void Description_longer_than_the_limit_is_rejected()
    {
        var result = SlaPolicy.Create("Gold", new string('x', SlaPolicy.DescriptionMaxLength + 1), ValidTargets());

        Assert.Equal(SlaPolicyErrors.DescriptionTooLong, result.Error);
    }

    [Fact]
    public void Targets_are_required()
    {
        Assert.Equal(SlaPolicyErrors.OneTargetPerPriority, SlaPolicy.Create("Gold", null, null).Error);
        Assert.Equal(SlaPolicyErrors.OneTargetPerPriority, SlaPolicy.Create("Gold", null, []).Error);
    }

    [Fact]
    public void A_missing_priority_is_rejected()
    {
        var targets = ValidTargets().Where(t => t.Priority != Priority.Critical).ToList();

        var result = SlaPolicy.Create("Gold", null, targets);

        Assert.Equal(SlaPolicyErrors.OneTargetPerPriority, result.Error);
    }

    [Fact]
    public void A_duplicated_priority_is_rejected_even_when_the_count_is_four()
    {
        SlaTargetDefinition[] targets =
        [
            new(Priority.Low, 480, 2400),
            new(Priority.Low, 240, 1440),
            new(Priority.High, 120, 960),
            new(Priority.Critical, 60, 480),
        ];

        var result = SlaPolicy.Create("Gold", null, targets);

        Assert.Equal(SlaPolicyErrors.OneTargetPerPriority, result.Error);
    }

    [Fact]
    public void An_undefined_priority_value_is_rejected()
    {
        var targets = ValidTargets()
            .Select(t => t.Priority == Priority.Critical ? t with { Priority = (Priority)99 } : t)
            .ToList();

        var result = SlaPolicy.Create("Gold", null, targets);

        Assert.Equal(SlaPolicyErrors.OneTargetPerPriority, result.Error);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-5, 60)]
    [InlineData(60, 0)]
    [InlineData(60, -1)]
    [InlineData(60, SlaPolicy.MaxTargetMinutes + 1)]
    [InlineData(SlaPolicy.MaxTargetMinutes + 1, SlaPolicy.MaxTargetMinutes + 1)]
    public void Targets_outside_the_allowed_range_are_rejected(int firstResponse, int resolution)
    {
        var targets = WithHighTarget(firstResponse, resolution);

        var result = SlaPolicy.Create("Gold", null, targets);

        Assert.True(result.IsFailure);
        Assert.Equal("SlaPolicy.TargetOutOfRange", result.Error.Code);
        Assert.Contains("High", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_largest_allowed_target_is_accepted()
    {
        var targets = WithHighTarget(SlaPolicy.MaxTargetMinutes, SlaPolicy.MaxTargetMinutes);

        Assert.True(SlaPolicy.Create("Gold", null, targets).IsSuccess);
    }

    [Fact]
    public void A_resolution_target_shorter_than_the_first_response_target_is_rejected()
    {
        var result = SlaPolicy.Create("Gold", null, WithHighTarget(120, 119));

        Assert.True(result.IsFailure);
        Assert.Equal("SlaPolicy.ResolutionShorterThanResponse", result.Error.Code);
    }

    [Fact]
    public void A_resolution_target_equal_to_the_first_response_target_is_allowed()
    {
        Assert.True(SlaPolicy.Create("Gold", null, WithHighTarget(120, 120)).IsSuccess);
    }

    [Fact]
    public void TargetFor_returns_the_target_for_each_priority()
    {
        var policy = SlaPolicy.Create("Gold", null, ValidTargets()).Value;

        Assert.Equal((480, 2400), Minutes(policy.TargetFor(Priority.Low)));
        Assert.Equal((240, 1440), Minutes(policy.TargetFor(Priority.Medium)));
        Assert.Equal((120, 960), Minutes(policy.TargetFor(Priority.High)));
        Assert.Equal((60, 480), Minutes(policy.TargetFor(Priority.Critical)));
    }

    [Fact]
    public void Update_changes_the_existing_target_rows_in_place()
    {
        var policy = SlaPolicy.Create("Gold", "v1", ValidTargets()).Value;
        var originalRows = policy.Targets.ToList();

        var result = policy.Update(
            " Gold v2 ",
            null,
            [
                new(Priority.Critical, 15, 120),
                new(Priority.High, 30, 240),
                new(Priority.Medium, 60, 480),
                new(Priority.Low, 120, 960),
            ]);

        Assert.True(result.IsSuccess);
        Assert.Equal("Gold v2", policy.Name);
        Assert.Null(policy.Description);
        Assert.Equal(originalRows, policy.Targets);
        Assert.Equal((15, 120), Minutes(policy.TargetFor(Priority.Critical)));
        Assert.Equal((120, 960), Minutes(policy.TargetFor(Priority.Low)));
    }

    [Fact]
    public void A_failed_update_leaves_the_policy_unchanged()
    {
        var policy = SlaPolicy.Create("Gold", "v1", ValidTargets()).Value;

        var result = policy.Update("Renamed", "v2", WithHighTarget(500, 100));

        Assert.True(result.IsFailure);
        Assert.Equal("Gold", policy.Name);
        Assert.Equal("v1", policy.Description);
        Assert.Equal((120, 960), Minutes(policy.TargetFor(Priority.High)));
    }

    [Fact]
    public void Each_policy_gets_its_own_identity()
    {
        var first = SlaPolicy.Create("A", null, ValidTargets()).Value;
        var second = SlaPolicy.Create("B", null, ValidTargets()).Value;

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(first.Id, second.Id);
    }

    private static List<SlaTargetDefinition> ValidTargets() =>
    [
        new(Priority.Low, 480, 2400),
        new(Priority.Medium, 240, 1440),
        new(Priority.High, 120, 960),
        new(Priority.Critical, 60, 480),
    ];

    private static List<SlaTargetDefinition> WithHighTarget(int firstResponse, int resolution) =>
        ValidTargets()
            .Select(t => t.Priority == Priority.High ? t with { FirstResponseMinutes = firstResponse, ResolutionMinutes = resolution } : t)
            .ToList();

    private static (int FirstResponse, int Resolution) Minutes(SlaTarget target) =>
        (target.FirstResponseMinutes, target.ResolutionMinutes);
}
