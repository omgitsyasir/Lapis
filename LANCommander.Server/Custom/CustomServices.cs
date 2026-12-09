using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Bridges;
using LANCommander.Server.Custom.ConfigPaths;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Devices;
using LANCommander.Server.Custom.Saves;
using LANCommander.Server.Custom.Settings;
using LANCommander.Server.Custom.Steam;
using LANCommander.Server.Custom.Updates;
using LANCommander.Server.Plugins;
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
        services.AddScoped<AchievementIconUploader>();

        // Devices, save branches and contents, play session devices, config paths
        services.AddScoped<ClientDeviceService>();
        services.AddScoped<LapisSaveService>();
        services.AddScoped<GameConfigPathService>();
        services.AddHostedService<LapisSaveEvents>();
        services.AddTransient<IStartupFilter, LapisSaveHeaderStartupFilter>();

        // Steam store artwork and metadata
        services.AddScoped<SteamStoreClient>();
        services.AddSingleton<SteamTrailerRemuxer>();
        services.AddScoped<SteamStoreImporter>();

        // Steam in the game lookup and the media search, through upstream's plugin extension points
        services.AddScoped<IMetadataProviderExtension, SteamMetadataProvider>();
        services.AddScoped<IMediaGrabberExtension, SteamMediaGrabber>();

        // Linked Steam trailers stream from Steam instead of the server's storage
        services.AddTransient<IStartupFilter, SteamLinkedMediaRedirect>();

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
