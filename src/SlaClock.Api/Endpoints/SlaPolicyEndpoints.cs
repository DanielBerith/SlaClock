using SlaClock.Api.Http;
using SlaClock.Application.Policies;

namespace SlaClock.Api.Endpoints;

internal static class SlaPolicyEndpoints
{
    public static IEndpointRouteBuilder MapSlaPolicyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/sla-policies").WithTags("SLA policies");

        group.MapGet("", async (SlaPolicyService policies, CancellationToken ct) =>
            TypedResults.Ok(await policies.ListAsync(ct)));

        group.MapGet("/{id:guid}", async (Guid id, SlaPolicyService policies, CancellationToken ct) =>
            (await policies.GetAsync(id, ct)).ToOk());

        group.MapPost("", async (SlaPolicyRequest request, SlaPolicyService policies, CancellationToken ct) =>
            (await policies.CreateAsync(request, ct)).ToCreated(p => $"/api/sla-policies/{p.Id}"));

        group.MapPut("/{id:guid}", async (Guid id, SlaPolicyRequest request, SlaPolicyService policies, CancellationToken ct) =>
            (await policies.UpdateAsync(id, request, ct)).ToOk());

        return app;
    }
}
