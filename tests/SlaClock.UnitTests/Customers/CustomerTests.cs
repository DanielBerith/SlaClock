using SlaClock.Domain.Customers;

namespace SlaClock.UnitTests.Customers;

public sealed class CustomerTests
{
    private static readonly Guid PolicyId = Guid.CreateVersion7();

    [Fact]
    public void Create_trims_the_name_and_links_the_policy()
    {
        var result = Customer.Create("  Contoso Ltd  ", PolicyId);

        Assert.True(result.IsSuccess);
        Assert.Equal("Contoso Ltd", result.Value.Name);
        Assert.Equal(PolicyId, result.Value.SlaPolicyId);
        Assert.NotEqual(Guid.Empty, result.Value.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Name_is_required(string? name)
    {
        Assert.Equal(CustomerErrors.NameRequired, Customer.Create(name, PolicyId).Error);
    }

    [Fact]
    public void Name_longer_than_the_limit_is_rejected()
    {
        Assert.True(Customer.Create(new string('c', Customer.NameMaxLength), PolicyId).IsSuccess);
        Assert.Equal(CustomerErrors.NameTooLong, Customer.Create(new string('c', Customer.NameMaxLength + 1), PolicyId).Error);
    }

    [Fact]
    public void A_policy_is_required()
    {
        Assert.Equal(CustomerErrors.SlaPolicyRequired, Customer.Create("Contoso", Guid.Empty).Error);
    }

    [Fact]
    public void Update_changes_the_name_and_the_policy()
    {
        var customer = Customer.Create("Contoso", PolicyId).Value;
        var newPolicy = Guid.CreateVersion7();

        var result = customer.Update(" Contoso Group ", newPolicy);

        Assert.True(result.IsSuccess);
        Assert.Equal("Contoso Group", customer.Name);
        Assert.Equal(newPolicy, customer.SlaPolicyId);
    }

    [Fact]
    public void A_failed_update_leaves_the_customer_unchanged()
    {
        var customer = Customer.Create("Contoso", PolicyId).Value;

        Assert.Equal(CustomerErrors.SlaPolicyRequired, customer.Update("Renamed", Guid.Empty).Error);
        Assert.Equal(CustomerErrors.NameRequired, customer.Update(" ", Guid.CreateVersion7()).Error);
        Assert.Equal("Contoso", customer.Name);
        Assert.Equal(PolicyId, customer.SlaPolicyId);
    }
}
