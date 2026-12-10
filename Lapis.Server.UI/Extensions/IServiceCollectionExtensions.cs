using Lapis.Server.UI.Providers;
using Lapis.Server.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Radzen;

namespace Lapis.Server.UI.Extensions;

public static class IServiceCollectionExtensions
{
    public static IServiceCollection AddLANCommanderServerUI(this IServiceCollection services)
    {
        services.AddSingleton<TimeProvider, LocalTimeProvider>();
        services.AddScoped<ScriptProvider>();
        services.AddScoped<UploadTracker>();

        services.AddRadzenComponents();

        services.AddScoped<Lapis.Server.UI.Services.NotificationService>();
        services.AddScoped<Lapis.Server.UI.Services.DialogService>();
        services.AddScoped<AlertService>();

        return services;
    }
}
