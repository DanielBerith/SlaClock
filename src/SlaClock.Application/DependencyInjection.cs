using Microsoft.Extensions.DependencyInjection;
using SlaClock.Application.Calendars;
using SlaClock.Application.Customers;
using SlaClock.Application.Policies;
using SlaClock.Application.Sla;
using SlaClock.Application.Tickets;

namespace SlaClock.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<SlaPolicyService>();
        services.AddScoped<CustomerService>();
        services.AddScoped<BusinessCalendarService>();
        services.AddScoped<SlaCalendarResolver>();
        services.AddScoped<TicketService>();
        services.AddScoped<TicketSlaService>();
        services.AddScoped<SlaMonitor>();
        return services;
    }
}
