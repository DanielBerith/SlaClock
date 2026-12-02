using System.Net;
using System.Net.Http.Json;
using SlaClock.Application.Customers;
using SlaClock.Domain.Policies;

namespace SlaClock.IntegrationTests;

public sealed class CustomerApiTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_a_customer_returns_201_and_it_can_be_fetched()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();

        using var response = await api.PostRawAsync("/api/customers", new CustomerRequest("  Contoso Ltd ", policy.Id));
        var created = await response.Content.ReadFromJsonAsync<CustomerResponse>(SlaClockApiFactory.Json, CT);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(created);
        Assert.Equal($"/api/customers/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal(new CustomerResponse(created.Id, "Contoso Ltd", policy.Id), created);
        Assert.Equal(created, await api.GetAsync<CustomerResponse>($"/api/customers/{created.Id}"));
    }

    [Fact]
    public async Task Customers_are_listed_by_name()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();
        await api.CreateCustomerAsync(policy.Id, "Northwind Traders");
        await api.CreateCustomerAsync(policy.Id, "Contoso Ltd");
        await api.CreateCustomerAsync(policy.Id, "Fabrikam Inc");

        var customers = await api.GetAsync<List<CustomerResponse>>("/api/customers");

        Assert.Equal(new[] { "Contoso Ltd", "Fabrikam Inc", "Northwind Traders" }, customers.Select(c => c.Name));
        Assert.All(customers, c => Assert.Equal(policy.Id, c.SlaPolicyId));
    }

    [Fact]
    public async Task Updating_a_customer_changes_its_name_and_policy()
    {
        await using var api = TestApi.Start();
        var standard = await api.CreatePolicyAsync("Standard");
        var premium = await api.CreatePolicyAsync(Requests.PremiumPolicy());
        var customer = await api.CreateCustomerAsync(standard.Id, "Contoso");

        var updated = await api.PutAsync<CustomerResponse>($"/api/customers/{customer.Id}", new CustomerRequest("Contoso Group", premium.Id));

        Assert.Equal(new CustomerResponse(customer.Id, "Contoso Group", premium.Id), updated);
        Assert.Equal(updated, await api.GetAsync<CustomerResponse>($"/api/customers/{customer.Id}"));
    }

    [Fact]
    public async Task A_customer_must_reference_an_existing_policy()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();
        var customer = await api.CreateCustomerAsync(policy.Id);
        var missingPolicy = Guid.NewGuid();

        var onCreate = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/customers", new CustomerRequest("Fabrikam", missingPolicy)), HttpStatusCode.BadRequest);
        var onUpdate = await TestApi.ExpectProblemAsync(
            api.PutRawAsync($"/api/customers/{customer.Id}", new CustomerRequest("Renamed", missingPolicy)), HttpStatusCode.BadRequest);

        Assert.Equal("Customer.SlaPolicyNotFound", onCreate.Code);
        Assert.Equal("Customer.SlaPolicyNotFound", onUpdate.Code);
        Assert.Equal(customer, await api.GetAsync<CustomerResponse>($"/api/customers/{customer.Id}"));
        Assert.Single(await api.GetAsync<List<CustomerResponse>>("/api/customers"));
    }

    [Fact]
    public async Task Name_and_policy_are_required()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();

        var noName = await TestApi.ExpectProblemAsync(api.PostRawAsync("/api/customers", new CustomerRequest(" ", policy.Id)), HttpStatusCode.BadRequest);
        var noPolicy = await TestApi.ExpectProblemAsync(api.PostRawAsync("/api/customers", new CustomerRequest("Contoso", Guid.Empty)), HttpStatusCode.BadRequest);
        var tooLong = await TestApi.ExpectProblemAsync(
            api.PostRawAsync("/api/customers", new CustomerRequest(new string('x', 201), policy.Id)), HttpStatusCode.BadRequest);

        Assert.Equal("Customer.NameRequired", noName.Code);
        Assert.Equal("Customer.SlaPolicyRequired", noPolicy.Code);
        Assert.Equal("Customer.NameTooLong", tooLong.Code);
    }

    [Fact]
    public async Task Unknown_customers_return_404()
    {
        await using var api = TestApi.Start();
        var policy = await api.CreatePolicyAsync();
        var unknown = Guid.NewGuid();

        var get = await TestApi.ExpectProblemAsync(api.GetRawAsync($"/api/customers/{unknown}"), HttpStatusCode.NotFound);
        var put = await TestApi.ExpectProblemAsync(
            api.PutRawAsync($"/api/customers/{unknown}", new CustomerRequest("Nobody", policy.Id)), HttpStatusCode.NotFound);

        Assert.Equal("Customer.NotFound", get.Code);
        Assert.Equal("Customer.NotFound", put.Code);
    }

    [Fact]
    public async Task Moving_a_customer_to_another_policy_affects_only_tickets_created_afterwards()
    {
        await using var api = TestApi.Start();
        api.SetTime("2026-03-02T09:00Z");
        var standard = await api.CreatePolicyAsync("Standard");
        var premium = await api.CreatePolicyAsync(Requests.PremiumPolicy());
        var customer = await api.CreateCustomerAsync(standard.Id);
        var before = await api.CreateTicketAsync(customer.Id, Priority.High);

        await api.PutAsync<CustomerResponse>($"/api/customers/{customer.Id}", new CustomerRequest(customer.Name, premium.Id));
        var after = await api.CreateTicketAsync(customer.Id, Priority.High);

        Assert.Equal(standard.Id, before.SlaPolicyId);
        Assert.Equal(TestApi.At("2026-03-02T11:00Z"), (await api.GetTicketAsync(before.Id)).FirstResponse.DueAt);
        Assert.Equal(premium.Id, after.SlaPolicyId);
        Assert.Equal(TestApi.At("2026-03-02T10:00Z"), after.FirstResponse.DueAt);

        // The older ticket keeps its own contract even when its priority changes.
        var reprioritised = await api.ChangePriorityAsync(before.Id, Priority.Critical);
        Assert.Equal(TestApi.At("2026-03-02T10:00Z"), reprioritised.FirstResponse.DueAt);
        Assert.Equal(60, reprioritised.FirstResponse.TargetMinutes);
    }
}
