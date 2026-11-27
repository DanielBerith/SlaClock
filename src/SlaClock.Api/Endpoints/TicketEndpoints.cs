using SlaClock.Api.Http;
using SlaClock.Application.Sla;
using SlaClock.Application.Tickets;

namespace SlaClock.Api.Endpoints;

internal static class TicketEndpoints
{
    public static IEndpointRouteBuilder MapTicketEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tickets").WithTags("Tickets");

        group.MapPost("", async (CreateTicketRequest request, TicketService tickets, CancellationToken ct) =>
            (await tickets.CreateAsync(request, ct)).ToCreated(t => $"/api/tickets/{t.Id}"));

        group.MapGet("", async ([AsParameters] TicketListQuery query, TicketService tickets, CancellationToken ct) =>
            (await tickets.ListAsync(query, ct)).ToOk());

        group.MapGet("/due-soon", async (int? withinMinutes, TicketSlaService sla, CancellationToken ct) =>
            (await sla.ListDueSoonAsync(withinMinutes, ct)).ToOk());

        group.MapGet("/{id:guid}", async (Guid id, TicketService tickets, CancellationToken ct) =>
            (await tickets.GetAsync(id, ct)).ToOk());

        group.MapGet("/{id:guid}/sla", async (Guid id, TicketSlaService sla, CancellationToken ct) =>
            (await sla.GetStatusAsync(id, ct)).ToOk());

        group.MapPut("/{id:guid}/status", async (Guid id, ChangeTicketStatusRequest request, TicketService tickets, CancellationToken ct) =>
            (await tickets.ChangeStatusAsync(id, request, ct)).ToOk());

        group.MapPut("/{id:guid}/priority", async (Guid id, ChangeTicketPriorityRequest request, TicketService tickets, CancellationToken ct) =>
            (await tickets.ChangePriorityAsync(id, request, ct)).ToOk());

        group.MapPost("/{id:guid}/first-response", async (Guid id, TicketService tickets, CancellationToken ct) =>
            (await tickets.RecordFirstResponseAsync(id, ct)).ToOk());

        return app;
    }
}
