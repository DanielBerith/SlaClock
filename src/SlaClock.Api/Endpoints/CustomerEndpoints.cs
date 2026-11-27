using SlaClock.Api.Http;
using SlaClock.Application.Customers;

namespace SlaClock.Api.Endpoints;

internal static class CustomerEndpoints
{
    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/customers").WithTags("Customers");

        group.MapGet("", async (CustomerService customers, CancellationToken ct) =>
            TypedResults.Ok(await customers.ListAsync(ct)));

        group.MapGet("/{id:guid}", async (Guid id, CustomerService customers, CancellationToken ct) =>
            (await customers.GetAsync(id, ct)).ToOk());

        group.MapPost("", async (CustomerRequest request, CustomerService customers, CancellationToken ct) =>
            (await customers.CreateAsync(request, ct)).ToCreated(c => $"/api/customers/{c.Id}"));

        group.MapPut("/{id:guid}", async (Guid id, CustomerRequest request, CustomerService customers, CancellationToken ct) =>
            (await customers.UpdateAsync(id, request, ct)).ToOk());

        return app;
    }
}
