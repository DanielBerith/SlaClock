using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Calendars;
using SlaClock.Application.Common;
using SlaClock.Application.Customers;
using SlaClock.Application.Policies;
using SlaClock.Application.Sla;
using SlaClock.Application.Tickets;
using SlaClock.Domain.Policies;
using SlaClock.Domain.Tickets;

namespace SlaClock.IntegrationTests;

/// <summary>
/// A running API plus typed helpers for the calls tests make most, so each test reads as the
/// scenario it checks. Every test starts its own instance with an empty database.
/// </summary>
internal sealed class TestApi : IAsyncDisposable
{
    private TestApi(SlaClockApiFactory factory)
    {
        Factory = factory;
        Http = factory.CreateClient();
    }

    public SlaClockApiFactory Factory { get; }

    public HttpClient Http { get; }

    public EventRecorder Events => Factory.Events;

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    private static JsonSerializerOptions Json => SlaClockApiFactory.Json;

    public static TestApi Start(bool seedDemoData = false, Action<IServiceCollection>? configureServices = null) =>
        new(new SlaClockApiFactory(seedDemoData, configureServices));

    public static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);

    public void SetTime(string iso) => Factory.Clock.SetUtcNow(At(iso));

    // ---- Generic HTTP helpers -------------------------------------------------------------

    public Task<T> GetAsync<T>(string url) => Http.GetAsync(url, CT).ReadAsync<T>(CT);

    public Task<T> PostAsync<T>(string url, object? body = null) =>
        (body is null ? Http.PostAsync(url, null, CT) : Http.PostAsJsonAsync(url, body, Json, CT)).ReadAsync<T>(CT);

    public Task<T> PutAsync<T>(string url, object body) => Http.PutAsJsonAsync(url, body, Json, CT).ReadAsync<T>(CT);

    public Task<HttpResponseMessage> SendRawJsonAsync(HttpMethod method, string url, string json) =>
        Http.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, CT);

    public Task<HttpResponseMessage> PostRawAsync(string url, object? body = null) =>
        body is null ? Http.PostAsync(url, null, CT) : Http.PostAsJsonAsync(url, body, Json, CT);

    public Task<HttpResponseMessage> PutRawAsync(string url, object body) => Http.PutAsJsonAsync(url, body, Json, CT);

    public Task<HttpResponseMessage> GetRawAsync(string url) => Http.GetAsync(url, CT);

    public Task<HttpResponseMessage> DeleteRawAsync(string url) => Http.DeleteAsync(url, CT);

    /// <summary>Asserts the status code and returns the problem details body.</summary>
    public static async Task<ProblemResponse> ExpectProblemAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(CT);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonSerializer.Deserialize<ProblemResponse>(body, Json)!;
    }

    public static async Task ExpectStatusAsync(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(CT);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {body}");
    }

    // ---- Domain helpers ---------------------------------------------------------------------

    public Task<SlaPolicyResponse> CreatePolicyAsync(string name = "Standard") =>
        PostAsync<SlaPolicyResponse>("/api/sla-policies", Requests.StandardPolicy(name));

    public Task<SlaPolicyResponse> CreatePolicyAsync(SlaPolicyRequest request) =>
        PostAsync<SlaPolicyResponse>("/api/sla-policies", request);

    public Task<CustomerResponse> CreateCustomerAsync(Guid policyId, string name = "Contoso") =>
        PostAsync<CustomerResponse>("/api/customers", new CustomerRequest(name, policyId));

    /// <summary>A customer on the Standard policy (Critical 60/480, High 120/960, Medium 240/1440, Low 480/2400).</summary>
    public async Task<CustomerResponse> CreateStandardCustomerAsync(string name = "Contoso")
    {
        var policy = await CreatePolicyAsync($"Standard for {name}");
        return await CreateCustomerAsync(policy.Id, name);
    }

    public Task<TicketResponse> CreateTicketAsync(Guid customerId, Priority priority, string title = "Checkout fails") =>
        PostAsync<TicketResponse>("/api/tickets", new CreateTicketRequest(customerId, title, null, priority));

    public Task<TicketResponse> GetTicketAsync(Guid id) => GetAsync<TicketResponse>($"/api/tickets/{id}");

    public Task<TicketSlaStatusResponse> GetSlaAsync(Guid id) => GetAsync<TicketSlaStatusResponse>($"/api/tickets/{id}/sla");

    public Task<TicketResponse> ChangeStatusAsync(Guid id, TicketStatus status) =>
        PutAsync<TicketResponse>($"/api/tickets/{id}/status", new ChangeTicketStatusRequest(status));

    public Task<TicketResponse> ChangePriorityAsync(Guid id, Priority priority) =>
        PutAsync<TicketResponse>($"/api/tickets/{id}/priority", new ChangeTicketPriorityRequest(priority));

    public Task<TicketResponse> RecordFirstResponseAsync(Guid id) =>
        PostAsync<TicketResponse>($"/api/tickets/{id}/first-response");

    public Task<PagedResult<TicketSummaryResponse>> ListTicketsAsync(string query = "") =>
        GetAsync<PagedResult<TicketSummaryResponse>>($"/api/tickets{query}");

    public Task<List<DueSoonResponse>> DueSoonAsync(int withinMinutes) =>
        GetAsync<List<DueSoonResponse>>($"/api/tickets/due-soon?withinMinutes={withinMinutes}");

    public Task<BusinessCalendarResponse> PutCalendarAsync(BusinessCalendarRequest request) =>
        PutAsync<BusinessCalendarResponse>("/api/calendar", request);

    /// <summary>One pass of the SLA monitor at the current fake time, as the background job would run it.</summary>
    public async Task<SlaMonitorResult> RunMonitorAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SlaMonitor>().RunAsync(CT);
    }

    public AsyncServiceScope CreateScope() => Factory.Services.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await Factory.DisposeAsync();
    }
}

/// <summary>Problem details as the API returns them, including the stable error code.</summary>
internal sealed record ProblemResponse(int Status, string? Title, string? Detail, string? Code);

internal static class Requests
{
    public static readonly DayOfWeek[] Weekdays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    public static SlaPolicyRequest StandardPolicy(string name = "Standard") => new(
        name,
        "Business-hours support",
        [
            new SlaTargetDto(Priority.Low, 480, 2400),
            new SlaTargetDto(Priority.Medium, 240, 1440),
            new SlaTargetDto(Priority.High, 120, 960),
            new SlaTargetDto(Priority.Critical, 60, 480),
        ]);

    public static SlaPolicyRequest PremiumPolicy(string name = "Premium") => new(
        name,
        "Faster targets",
        [
            new SlaTargetDto(Priority.Low, 240, 1440),
            new SlaTargetDto(Priority.Medium, 120, 960),
            new SlaTargetDto(Priority.High, 60, 480),
            new SlaTargetDto(Priority.Critical, 30, 240),
        ]);

    public static BusinessCalendarRequest Calendar(
        string timeZoneId = "UTC",
        int opensHour = 9,
        int closesHour = 17,
        IReadOnlyList<DayOfWeek>? workingDays = null,
        params HolidayDto[] holidays) =>
        new("Default", timeZoneId, new TimeOnly(opensHour, 0), new TimeOnly(closesHour, 0), workingDays ?? Weekdays, holidays);
}
