using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Core.Saves;
using Lapis.Launcher.Custom.Compatibility;
using Lapis.Launcher.Custom.Identity;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Overlay;
using Lapis.Launcher.Drivers.Gbe;
using Lapis.Launcher.Services.Install;
using Lapis.SDK;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Transfers;

/// <summary>Caches a Steam game's artwork and store page (description, credits, DRM and anti-cheat notices) through <see cref="RecordArtwork"/>, for the pipeline.</summary>
public sealed class SteamMetadataCacher(RecordArtwork artwork) : IMetadataCacher
{
    public async Task CacheAsync(GameEntity game, CancellationToken cancellationToken = default)
    {
        if (game.CatalogKey.TryGetSteamAppId(out var appId) && appId is > 0 and <= int.MaxValue)
            await artwork.EnsureSteamAsync((int)appId, cancellationToken);
    }
}

/// <summary>
/// The player's overlay choices for the pipeline and the launcher: Lapis GBE by default and applied automatically
/// when it's safe, with the player's name and SteamID (Settings → Player Identity) and the runtime overrides
/// (DLC unlock, controller slots) written into the overlay.
/// </summary>
public sealed class LapisOverlayPreferences(
    LapisPlayerIdentity? identity = null,
    LapisRuntimeOverrides? overrides = null,
    LapisStore? store = null) : IOverlayPreferences
{
    private const string Key = "overlay:preferences";

    public string? DefaultProvider
    {
        get => Read().DefaultProvider;
    }

    public bool AutoApply => Read().AutoApply;

    public GameRuntimeProfile ProfileFor(GameEntity game)
    {
        var runtime = overrides?.Resolve(game.Id);
        var name = identity == null ? null : Task.Run(() => identity.GetPersonaNameAsync()).GetAwaiter().GetResult();

        return new GameRuntimeProfile
        {
            PlayerName = name,
            SteamId = identity?.GetSteamId(),
            UnlockAllDlc = runtime?.UnlockAllDlc ?? true,
            PrimaryController = runtime?.PrimaryController,
            IsolateController = runtime?.IsolateController ?? false,
        };
    }

    /// <summary>Saves the default provider (null for none) and whether it's applied automatically.</summary>
    public void Save(string? provider, bool autoApply)
        => store?.Set(Key, System.Text.Json.JsonSerializer.Serialize(new Saved(provider, autoApply)));

    private Saved Read()
    {
        try
        {
            if (store?.Get(Key) is { } json && System.Text.Json.JsonSerializer.Deserialize<Saved>(json) is { } saved)
                return saved;
        }
        catch (Exception)
        {
            // Unreadable: the default
        }

        return new Saved(LapisGbeOverlayProvider.ProviderKey, true);
    }

    private sealed record Saved(string? DefaultProvider, bool AutoApply);
}

/// <summary>The Wine/Proton prefix a game runs in on Linux, from the compatibility runner, for translating its save paths.</summary>
public sealed class LapisPrefixProvider(IServiceProvider services) : IPrefixProvider
{
    public async Task<PrefixTarget?> ForAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        if (!LapisCompatibility.IsSupported || services.GetService<LapisCompatibility>() is not { } compat)
            return null;

        return await compat.ResolveSavePrefixAsync(recordId) is { } prefix ? new PrefixTarget(prefix.WinePrefix, prefix.UserName) : null;
    }
}

public static class LapisTransferServices
{
    /// <summary>
    /// The transfer manager and its pipeline, the depot driver, Lapis GBE, the local launch engine and offline
    /// verification (records.db, Core and the drivers; the launcher supplies the adapters).
    /// </summary>
    public static IServiceCollection AddLapisTransfers(this IServiceCollection services)
    {
        services.AddSingleton<Blake3TreeHasher>();
        services.AddSingleton<ITreeHasher>(sp => sp.GetRequiredService<Blake3TreeHasher>());
        services.AddSingleton<IFileHasher>(sp => sp.GetRequiredService<Blake3TreeHasher>());
        services.AddSingleton<IInstallVerifier, LocalTreeVerifier>();
        services.AddSingleton<InstallVerificationService>();

        // Lapis GBE's files live in the Lapis data folder (Overlays/lapis-gbe/); without them it's not configured
        services.AddSingleton<IGbeBinarySource>(_ => new FolderGbeBinarySource(() => AppPaths.GetConfigPath("Overlays", "lapis-gbe")));
        services.AddSingleton<LapisGbeOverlayProvider>();
        services.AddSingleton<IOverlayProvider>(sp => sp.GetRequiredService<LapisGbeOverlayProvider>());
        services.AddSingleton<LapisOverlayPreferences>();
        services.AddSingleton<IOverlayPreferences>(sp => sp.GetRequiredService<LapisOverlayPreferences>());
        services.AddSingleton<IMetadataCacher, SteamMetadataCacher>();

        services.AddSingleton<DepotAcquisitionDriver>();
        services.AddSingleton<IAcquisitionDriver>(sp => sp.GetRequiredService<DepotAcquisitionDriver>());

        services.AddSingleton(sp => PipelineSteps.Default(
            sp.GetRequiredService<IGameRecordRegistrar>(),
            sp.GetRequiredService<ICatalogService>(),
            sp.GetRequiredService<IGameMetadataStore>(),
            sp.GetService<IMetadataCacher>(),
            sp.GetService<ITreeHasher>(),
            sp.GetServices<IOverlayProvider>(),
            sp.GetService<IOverlayPreferences>(),
            logger: sp.GetService<ILogger<PostAcquisitionPipeline>>()));

        services.AddSingleton<TransferManager>();

        services.AddSingleton<IPrefixProvider, LapisPrefixProvider>();
        services.AddSingleton<ISaveStateReader, SaveStateReader>();
        services.AddSingleton<Lapis.Launcher.Core.Launching.GameLauncher>();

        return services;
    }
}
