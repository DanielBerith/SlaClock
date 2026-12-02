using System.Net;
using System.Net.Http.Json;
using SlaClock.Application.Policies;
using SlaClock.Domain.Policies;

namespace SlaClock.IntegrationTests;

public sealed class SlaPolicyApiTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_a_policy_returns_201_with_its_location()
    {
        await using var api = TestApi.Start();

        using var response = await api.PostRawAsync("/api/sla-policies", Requests.StandardPolicy());
        var created = await response.Content.ReadFromJsonAsync<SlaPolicyResponse>(SlaClockApiFactory.Json, CT);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(created);
        Assert.Equal($"/api/sla-policies/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal("Standard", created.Name);
        Assert.Equal(
            new[] { Priority.Low, Priority.Medium, Priority.High, Priority.Critical },
            created.Targets.Select(t => t.Priority));

        var fetched = await api.GetAsync<SlaPolicyResponse>(response.Headers.Location!.ToString());
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(created.Targets, fetched.Targets);
    }

    [Fact]
    public async Task Policies_are_listed_by_name()
    {
        await using var api = TestApi.Start();
        await api.CreatePolicyAsync("Standard");
        await api.CreatePolicyAsync(Requests.PremiumPolicy("Premium"));
        await api.CreatePolicyAsync("Basic");

        var policies = await api.GetAsync<List<SlaPolicyResponse>>("/api/sla-policies");

        Assert.Equal(new[] { "Basic", "Premium", "Standard" }, policies.Select(p => p.Name));
    }

    [Fact]
    public async Task An_empty_system_has_no_policies()
    {
        await using var api = TestApi.Start();

        Assert.Empty(await api.GetAsync<List<SlaPolicyResponse>>("/api/sla-policies"));
    }

    [Fact]
    public async Task Unknown_policies_return_404()
    {
        await using var api = TestApi.Start();
        var unknown = Guid.NewGuid();

        var get = await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/sla-policies/{unknown}"), HttpStatusCode.NotFound);
        var put = await TestApi.ExpectProblemAsync(api.PutRawAsync($"/api/sla-policies/{unknown}", Requests.StandardPolicy()), HttpStatusCode.NotFound);

        Assert.Equal("SlaPolicy.NotFound", get.Code);
        Assert.Equal("SlaPolicy.NotFound", put.Code);
        Assert.Contains(unknown.ToString(), get.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Updating_a_policy_replaces_its_name_description_and_targets()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync("Standard");

        var updated = await api.PutAsync<SlaPolicyResponse>($"/api/sla-policies/{policy.Id}", Requests.PremiumPolicy("Standard v2"));

        Assert.Equal(policy.Id, updated.Id);
        Assert.Equal("Standard v2", updated.Name);
        Assert.Equal("Faster targets", updated.Description);
        Assert.Equal(Requests.PremiumPolicy().Targets, updated.Targets);
        Assert.Equal(updated, await api.GetAsync<SlaPolicyResponse>($"/api/sla-policies/{policy.Id}"), new PolicyComparer());
    }

    [Fact]
    public async Task Policy_names_are_unique_regardless_of_case_and_spacing()
    {
        await using var api = TestApi.Start();
        await api.CreatePolicyAsync("Standard");

        var problem = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/sla-policies", Requests.StandardPolicy("  STANDARD ")),
            HttpStatusCode.Conflict);

        Assert.Equal("SlaPolicy.NameTaken", problem.Code);
        Assert.Single(await api.GetAsync<List<SlaPolicyResponse>>("/api/sla-policies"));
    }

    [Fact]
    public async Task Renaming_onto_another_policy_is_rejected_but_keeping_the_own_name_is_allowed()
    {
        await using var api = TestApi.Start();
        await api.CreatePolicyAsync("Standard");
        var premium = await api.CreatePolicyAsync(Requests.PremiumPolicy("Premium"));

        var clash = await TestApi.ExpectProblemAsync(
            api.PutRawAsync($"/api/sla-policies/{premium.Id}", Requests.PremiumPolicy("standard")),
            HttpStatusCode.Conflict);
        var sameName = await api.PutAsync<SlaPolicyResponse>(
            $"/api/sla-policies/{premium.Id}",
            Requests.PremiumPolicy("Premium") with { Description = "Renewed" });

        Assert.Equal("SlaPolicy.NameTaken", clash.Code);
        Assert.Equal("Renewed", sameName.Description);
        Assert.Equal("Premium", (await api.GetAsync<SlaPolicyResponse>($"/api/sla-policies/{premium.Id}")).Name);
    }

    [Theory]
    [InlineData("missing-critical", "SlaPolicy.OneTargetPerPriority")]
    [InlineData("no-targets", "SlaPolicy.OneTargetPerPriority")]
    [InlineData("resolution-before-response", "SlaPolicy.ResolutionShorterThanResponse")]
    [InlineData("zero-minutes", "SlaPolicy.TargetOutOfRange")]
    [InlineData("blank-name", "SlaPolicy.NameRequired")]
    public async Task Invalid_policies_are_rejected_with_a_validation_problem(string scenario, string expectedCode)
    {
        await using var api = TestApi.Start();

        var problem = await TestApi.ExpectProblemAsync(api.PostRawAsync("/api/sla-policies", InvalidPolicy(scenario)), HttpStatusCode.BadRequest);

        Assert.Equal(expectedCode, problem.Code);
        Assert.Equal(400, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
        Assert.Empty(await api.GetAsync<List<SlaPolicyResponse>>("/api/sla-policies"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "name": "X", "targets": [ { "priority": "Urgent", "firstResponseMinutes": 1, "resolutionMinutes": 2 } ] }""")]
    [InlineData("""{ "name": "X", "targets": [ { "priority": "Low", "firstResponseMinutes": "soon", "resolutionMinutes": 2 } ] }""")]
    public async Task Malformed_bodies_are_bad_requests(string json)
    {
        await using var api = TestApi.Start();

        await TestApi.ExpectStatusAsync(api.SendRawJsonAsync(HttpMethod.Post, "/api/sla-policies", json), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Editing_a_policy_changes_new_deadlines_but_not_existing_ones()
    {
        await using var api = TestApi.Start();
        api.SetTime("2026-03-02T09:00Z");
        var policy = await api.CreatePolicyAsync("Standard");
        var customer = await api.CreateCustomerAsync(policy.Id);
        var existing = await api.CreateTicketAsync(customer.Id, Priority.High);

        var tighter = Requests.StandardPolicy() with
        {
            Targets = Requests.StandardPolicy().Targets!
                .Select(t => t.Priority == Priority.High ? t with { FirstResponseMinutes = 30 } : t)
                .ToList(),
        };
        await api.PutAsync<SlaPolicyResponse>($"/api/sla-policies/{policy.Id}", tighter);
        var created = await api.CreateTicketAsync(customer.Id, Priority.High);

        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), (await api.GetTicketAsync(existing.Id)).FirstResponse.DueAt);
        Assert.Equal(TestApi.At("2026-03-02T09:30Z"), created.FirstResponse.DueAt);

        // A priority change recalculates with the policy's current targets.
        await api.ChangePriorityAsync(existing.Id, Priority.Low);
        var recalculated = await api.ChangePriorityAsync(existing.Id, Priority.High);
        Assert.Equal(TestApi.At("2026-03-02T09:30Z"), recalculated.FirstResponse.DueAt);
    }

    private static SlaPolicyRequest InvalidPolicy(string scenario)
    {
        var valid = Requests.StandardPolicy();
        var targets = valid.Targets!;
        return scenario switch
        {
            "missing-critical" => valid with { Targets = targets.Where(t => t.Priority != Priority.Critical).ToList() },
            "no-targets" => valid with { Targets = null },
            "resolution-before-response" => valid with
            {
                Targets = targets.Select(t => t.Priority == Priority.Low ? t with { ResolutionMinutes = 10 } : t).ToList(),
            },
            "zero-minutes" => valid with
            {
                Targets = targets.Select(t => t.Priority == Priority.Medium ? t with { FirstResponseMinutes = 0 } : t).ToList(),
            },
            "blank-name" => valid with { Name = "   " },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
    }

    private sealed class PolicyComparer : IEqualityComparer<SlaPolicyResponse>
    {
        public bool Equals(SlaPolicyResponse? x, SlaPolicyResponse? y) =>
            x is not null && y is not null
            && x.Id == y.Id && x.Name == y.Name && x.Description == y.Description
            && x.Targets.SequenceEqual(y.Targets);

        public int GetHashCode(SlaPolicyResponse obj) => obj.Id.GetHashCode();
    }
}
