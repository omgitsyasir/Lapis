using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.P2P;
using Lapis.Launcher.Custom.Library;
using Lapis.Launcher.Custom.Sources;
using Lapis.Launcher.Drivers.P2P;
using Lapis.Launcher.Legacy;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Lapis.Launcher.Views;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Services;
using Lapis.Launcher.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Features.GameDetail;

/// <summary>
/// The launcher's <see cref="IGameActions"/>: a record plays through the local launch engine, a server's game
/// through the server's flow (its scripts and save sync), and a game is gotten from the source the player picks.
/// Every failure comes back as words in an <see cref="ActionResult"/>.
/// </summary>
public sealed class LauncherGameActions(IServiceProvider services) : IGameActions
{
    public async Task<ActionResult> PlayAsync(GameEntity game)
    {
        var serverId = ServerIdOf(game);
        var playId = serverId ?? game.Id;
        string? status = null;

        // A record no server holds (and a staged one: Configure & Play) plays through the launch engine
        if (await LocalGamePlay.TryPlayAsync(services, playId, game.Title, s => status = s, _ => { }))
            return new(true, status);

        // A server's game plays through the server's flow
        if (services.GetService<MainWindowViewModel>()?.ShellViewModel is { } shell)
        {
            await shell.RunGameByIdAsync(playId);
            return ActionResult.Done;
        }

        return ActionResult.Failed($"{game.Title} can't be started here.");
    }

    public async Task<ActionResult> InstallAsync(GameEntity game, GameSource source)
    {
        switch (source.Kind)
        {
            case GameSourceKind.Server when ServerIdOf(game) is { } id:
                return await InstallFromServerAsync(game, id);

            case GameSourceKind.Peer:
                return await InstallFromPeerAsync(game, source);

            case GameSourceKind.Depot:
                return InstallWithTool(game, source);

            case GameSourceKind.Discover when game.CatalogKey.TryGetSteamAppId(out var appId):
                return OpenSteam(appId);

            default:
                return ActionResult.Failed($"{game.Title} can't be gotten from {source.Label ?? source.Kind.ToString()} here.");
        }
    }

    public async Task<ActionResult> VerifyAsync(GameEntity game)
    {
        if (services.GetService<InstallVerificationService>() is not { } verifier || !game.HasRecord)
            return ActionResult.Failed("Files can't be verified here.");

        var result = await verifier.VerifyAsync(game.Id, markBroken: true);
        return result == null ? ActionResult.Failed("There is nothing to verify.") : new(result.IsOk, InstallVerificationService.Summarize(result));
    }

    public async Task<ActionResult> ShareAsync(GameEntity game)
    {
        if (services.GetService<IP2PService>() is not { Status: P2PStatus.Running } p2p)
            return ActionResult.Failed("Peer-to-peer isn't running. Pair a device in Settings → P2P Mesh & Peers.");

        if (game.Install is not { TreeHash: { Length: > 0 } hash } install)
            return ActionResult.Failed("The game's files aren't hashed yet. Verify them first, then share.");

        // Shared with the player's own devices; a friend's access is a per-peer choice in Settings
        var peers = (await p2p.ListPeersAsync()).Where(p => p.Role is PeerRole.Full or PeerRole.Admin).Select(p => p.PeerId).ToList();
        var size = SafeSize(install.Directory);
        var share = await p2p.ShareGameAsync(new ShareGameRequest(game.CatalogKey, game.Title, hash, install.Directory, size, peers));
        return share == null
            ? ActionResult.Failed("The game couldn't be shared.")
            : new(true, peers.Count == 0 ? "Shared. Pair one of your own devices to let it get the game." : $"Shared with {peers.Count} of your device{(peers.Count == 1 ? "" : "s")}.");
    }

    public Task<ActionResult> OpenFolderAsync(GameEntity game)
    {
        if (game.Install?.Directory is not { Length: > 0 } folder || !Directory.Exists(folder))
            return Task.FromResult(ActionResult.Failed("The game's folder isn't on this computer."));

        try
        {
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            return Task.FromResult(ActionResult.Done);
        }
        catch (Exception ex)
        {
            return Task.FromResult(ActionResult.Failed(ex.Message));
        }
    }

    public async Task<ActionResult> ReportIssueAsync(GameEntity game)
    {
        if (ServerIdOf(game) is not { } gameId)
            return ActionResult.Failed("This game has no server to report an issue to.");

        var issues = services.GetRequiredService<IssueClient>();
        SDK.Models.IssueAttachmentLimits limits;

        try
        {
            limits = await issues.GetLimitsAsync();
        }
        catch (Exception)
        {
            limits = SDK.Models.IssueAttachmentLimits.Default;
        }

        var submitted = await ReportIssueOverlay.ShowAsync(game.Title, async (title, description, attachments) =>
        {
            try
            {
                await issues.OpenAsync(title, description, gameId, attachments, limits);
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest })
            {
                return ex.Message;
            }
            catch (Exception ex)
            {
                return $"Could not send the report: {ex.Message}";
            }
        }, limits);

        return submitted ? new(true, "Thanks. Your report has been sent.") : ActionResult.Done;
    }

    // ----- Sources -----

    private async Task<ActionResult> InstallFromServerAsync(GameEntity game, Guid serverGameId)
    {
        using var scope = services.CreateScope();
        var install = scope.ServiceProvider.GetRequiredService<InstallService>();
        var folder = services.GetService<LocalLibrarySettings>()?.InstallDirectory(services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories) ?? "";

        await install.Add(new Game { Id = serverGameId, Title = game.Title }, string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, ExternalToolArguments.SafeFolderName(game.Title, 0)));
        return new(true, $"{game.Title} was added to Downloads.");
    }

    private async Task<ActionResult> InstallFromPeerAsync(GameEntity game, GameSource source)
    {
        if (services.GetService<TransferManager>() is not { } transfers || services.GetService<IP2PService>() is not { Status: P2PStatus.Running })
            return ActionResult.Failed("Peer-to-peer isn't running. Pair a device in Settings → P2P Mesh & Peers.");

        if (string.IsNullOrEmpty(source.ManifestHash))
            return ActionResult.Failed("That peer's copy has no build hash to check against.");

        var root = services.GetService<LocalLibrarySettings>()?.InstallDirectory(services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories) ?? "";
        var destination = Path.Combine(root, ExternalToolArguments.SafeFolderName(game.Title, 0));
        await transfers.EnqueueAsync(P2PAcquisitionDriver.RequestFor(game.CatalogKey, game.Title, destination, source.Scope, source.ManifestHash, source.Label));
        return new(true, $"Getting {game.Title} from {source.Label ?? "a peer"}. Follow it in Downloads.");
    }

    private ActionResult InstallWithTool(GameEntity game, GameSource source)
    {
        if (services.GetService<ExternalToolRunner>() is not { } runner || services.GetService<ExternalToolStore>() is not { } tools)
            return ActionResult.Failed("External tools can't run here.");

        if (!game.CatalogKey.TryGetSteamAppId(out var appId) || tools.List().FirstOrDefault(t => t.Id.ToString("N") == source.Scope) is not { } tool)
            return ActionResult.Failed("That tool isn't set up any more. Check Settings → Sources & Extensions.");

        try
        {
            var directories = services.GetService<ISettingsProvider>()?.CurrentValue.Games?.InstallDirectories;
            runner.Start(tool, runner.ContextFor((int)appId, game.Title, directories));

            if (services.GetService<RecordArtwork>() is { } artwork)
                _ = artwork.CacheSteamAsync((int)appId, null);

            return new(true, $"{tool.Name} is getting {game.Title}. Follow it in Downloads.");
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<LauncherGameActions>>()?.LogWarning(ex, "[Install] {Tool} couldn't start", tool.Name);
            return ActionResult.Failed($"{tool.Name} couldn't start: {ex.Message}");
        }
    }

    private static ActionResult OpenSteam(long appId)
    {
        try
        {
            Process.Start(new ProcessStartInfo($"steam://install/{appId}") { UseShellExecute = true });
            return new(true, "Sent to Steam. Once it's installed, Lapis finds it when its folder is one of your library folders.");
        }
        catch (Exception)
        {
            return ActionResult.Failed("Steam couldn't be opened. Is it installed?");
        }
    }

    /// <summary>The server's game id when the game is bound to a server (its source's external key).</summary>
    public static Guid? ServerIdOf(GameEntity game)
        => game.Sources.FirstOrDefault(s => s.Kind == GameSourceKind.Server) is { } source && Guid.TryParse(source.ExternalKey, out var id) ? id : null;

    private static long SafeSize(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
