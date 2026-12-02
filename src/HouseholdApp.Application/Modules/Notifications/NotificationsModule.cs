using HouseholdApp.Application.Modules.Notifications.Application;
using HouseholdApp.Application.Modules.Notifications.Application.Ports;
using HouseholdApp.Application.Modules.Notifications.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace HouseholdApp.Application.Modules.Notifications;

public static class NotificationsModule
{
    /// <summary>Activity source of background push delivery; the host adds it to tracing.</summary>
    public const string ActivitySourceName = "HouseholdApp.Notifications";

    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PushOptions>(configuration.GetSection("Push"));
        services.AddScoped<IPushSubscriptionCommands, PushSubscriptionRepository>();
        services.AddHttpClient<IWebPushClientAdapter, WebPushClientAdapter>();
        services.AddScoped<WebPushSender>();
        services.AddSingleton<PushQueue>();
        services.AddSingleton<IPushSender, QueuedPushSender>();
        services.AddHostedService<PushDeliveryService>();
        return services;
    }
}
