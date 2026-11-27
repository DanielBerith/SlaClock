using System.Text.Json.Serialization;
using SlaClock.Api.Endpoints;
using SlaClock.Api.Http;
using SlaClock.Application;
using SlaClock.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapSlaPolicyEndpoints();
app.MapCustomerEndpoints();
app.MapCalendarEndpoints();
app.MapTicketEndpoints();

await app.Services.InitializeDatabaseAsync();

await app.RunAsync();

/// <summary>Entry point; exposed for WebApplicationFactory in the integration tests.</summary>
public partial class Program;
