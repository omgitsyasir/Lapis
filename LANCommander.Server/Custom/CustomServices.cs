using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Bridges;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Settings;
using LANCommander.Server.Custom.Steam;
using LANCommander.Server.Custom.Updates;
using LANCommander.Server.Services.Abstractions;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LANCommander.Server.Custom;

/// <summary>
/// The Lapis server's single registration entry point, called from <c>Program.cs</c> beside
/// <c>AddLANCommanderServices()</c>. Its endpoints are mapped by <see cref="LapisEndpoints.MapLapisEndpoints"/>.
/// </summary>
public static class CustomServices
{
    public static WebApplicationBuilder AddCustomServer(this WebApplicationBuilder builder)
    {
        var services = builder.Services;

        // Version header on every response, and update checks against Lapis's repository
        services.AddTransient<IStartupFilter, LapisVersionHeaderStartupFilter>();
        services.Replace(ServiceDescriptor.Scoped<IGitHubService, LapisGitHubService>());

        // Lapis-owned tables, migrated after upstream's
        services.AddSingleton<LapisDatabase>();
        services.AddHostedService<LapisDatabaseStartup>();

        services.AddScoped<LapisSettingsService>();
        services.AddScoped<BridgeProfileService>();

        // Achievements
        services.AddScoped<AchievementIconStore>();
        services.AddScoped<AchievementSchemaWriter>();
        services.AddScoped<AchievementService>();
        services.AddScoped<SteamAchievementImporter>();
        services.AddScoped<GoldbergAchievementImporter>();
        services.AddScoped<GoldbergSteamSettingsExporter>();

        // Steam store artwork and metadata
        services.AddScoped<SteamStoreImporter>();

        // The Web API key is in the query string, so the client logs nothing
        services.AddHttpClient(SteamAchievementImporter.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Lapis-Server/1.0");
            })
            .RemoveAllLoggers();

        return builder;
    }
}
