using System.Globalization;
using System.Text;
using Lapis.Launcher.Core.Acquisition.Pipeline;
using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;

namespace Lapis.Launcher.Drivers.Gbe;

/// <summary>The emulator libraries Lapis GBE puts over a game's Steam API libraries.</summary>
/// <param name="Windows32"><c>steam_api.dll</c> (x86).</param>
/// <param name="Windows64"><c>steam_api64.dll</c> (x64).</param>
/// <param name="Linux64"><c>libsteam_api.so</c> (native Linux).</param>
public sealed record GbeBinaries(string? Windows32, string? Windows64, string? Linux64, string? Version)
{
    public bool Any => Windows32 != null || Windows64 != null || Linux64 != null;
}

/// <summary>Where Lapis GBE's own files are.</summary>
public interface IGbeBinarySource
{
    /// <summary>The files, or null when none are installed.</summary>
    GbeBinaries? Find();
}

/// <summary>A folder holding <c>steam_api.dll</c>, <c>steam_api64.dll</c> and/or <c>libsteam_api.so</c> (and optionally <c>VERSION.txt</c>).</summary>
public sealed class FolderGbeBinarySource(Func<string?> folder) : IGbeBinarySource
{
    public GbeBinaries? Find()
    {
        var root = folder();

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return null;

        string? Existing(string name) => File.Exists(Path.Combine(root, name)) ? Path.Combine(root, name) : null;

        var version = Existing("VERSION.txt") is { } file ? SafeRead(file) : null;
        var binaries = new GbeBinaries(Existing("steam_api.dll"), Existing("steam_api64.dll"), Existing("libsteam_api.so"), version);

        return binaries.Any ? binaries : null;
    }

    private static string? SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Lapis GBE: replaces a game's Steam API libraries with the emulator's and writes <c>steam_settings/</c> beside
/// them (the player's name and SteamID, DLC unlock, optional offline sandbox), as one overlay layer
/// (<see cref="OverlayLayerWriter"/>). A game whose files or store page show Denuvo-class DRM or a kernel
/// anti-cheat is refused here too, in <see cref="PlanAsync"/> and again in <see cref="ApplyAsync"/>: no
/// caller, plugin or confirmation can get an emulator onto it. A title with any other known protection (SteamStub,
/// third-party accounts) is <see cref="OverlaySafety.AskFirst"/>.
/// </summary>
public sealed class LapisGbeOverlayProvider(IGbeBinarySource binaries, IFileHasher hasher, TimeProvider? time = null) : IOverlayProvider
{
    public const string ProviderKey = "lapis-gbe";

    private readonly OverlayLayerWriter _writer = new(hasher, time);

    public string Key => ProviderKey;

    public string DisplayName => "Lapis GBE";

    public bool IsConfigured => binaries.Find() != null;

    public OverlayManifest? Current(GameEntity game)
        => game.Install?.Directory is { Length: > 0 } root && Directory.Exists(root) ? OverlayLayerWriter.Read(root, Key) : null;

    public Task<OverlayPlan> PlanAsync(GameEntity game, GameRuntimeProfile profile, CancellationToken cancellationToken = default)
        => Task.FromResult(Plan(game, profile, out _));

    public async Task<OverlayResult> ApplyAsync(GameEntity game, OverlayPlan plan, CancellationToken cancellationToken = default)
    {
        // Planned again from the files as they are now: nothing a caller passes in can lift the guard
        var fresh = Plan(game, plan.Profile ?? new GameRuntimeProfile(), out var sources);

        if (fresh.Safety is OverlaySafety.Blocked or OverlaySafety.NotApplicable)
            return new OverlayResult(false, fresh.Reason);

        var root = game.Install!.Directory;
        var found = binaries.Find();

        try
        {
            var manifest = await _writer.ApplyAsync(root, Key, found?.Version, sources, cancellationToken).ConfigureAwait(false);
            return new OverlayResult(true, null, manifest.TreeHash, manifest);
        }
        catch (Exception ex) when (ex is OverlayException or IOException or UnauthorizedAccessException)
        {
            return new OverlayResult(false, ex is UnauthorizedAccessException ? $"Windows wouldn't let Lapis write there ({ex.Message}). Antivirus can do that to emulator files." : ex.Message);
        }
    }

    public Task<OverlayResult> RemoveAsync(GameEntity game, CancellationToken cancellationToken = default)
    {
        if (game.Install?.Directory is not { Length: > 0 } root || !Directory.Exists(root))
            return Task.FromResult(new OverlayResult(false, "The game's folder isn't there."));

        try
        {
            _writer.Remove(root, Key);
            return Task.FromResult(new OverlayResult(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new OverlayResult(false, ex.Message));
        }
    }

    private OverlayPlan Plan(GameEntity game, GameRuntimeProfile profile, out List<OverlayFileSource> sources)
    {
        sources = [];

        if (game.Install?.Directory is not { Length: > 0 } root || !Directory.Exists(root))
            return OverlayPlan.Blocked(Key, "The game isn't installed here.");

        var inspection = InstallInspector.Inspect(root, game.Title);
        var protection = InstallInspector.Merge(game.Metadata.Protection, inspection.Protection);
        var guard = OverlayGuard.Check(protection);

        if (guard.Blocked)
            return OverlayPlan.Blocked(Key, guard.Reason!);

        if (!inspection.UsesSteamApi)
            return OverlayPlan.NotApplicable(Key, "No Steam API library to replace.");

        var found = binaries.Find();

        if (found == null)
            return OverlayPlan.Blocked(Key, "Lapis GBE's files aren't installed.");

        var appId = AppIdOf(game, inspection, root);

        if (appId == null)
            return OverlayPlan.Blocked(Key, "No Steam AppID is known for this game (no steam:… key and no steam_appid.txt).");

        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var relative in inspection.SteamApiFiles)
        {
            var name = Path.GetFileName(relative);
            var source = name.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase) ? found.Windows64
                : name.Equals("steam_api.dll", StringComparison.OrdinalIgnoreCase) ? found.Windows32
                : name.StartsWith("libsteam_api", StringComparison.OrdinalIgnoreCase) ? found.Linux64
                : null;

            if (source == null)
                continue; // An odd name (steam_api_backup.dll...) or an architecture the emulator doesn't ship

            sources.Add(OverlayFileSource.FromFile(relative, source));
            replaced.Add(relative);
            folders.Add(Path.GetDirectoryName(relative.Replace('/', Path.DirectorySeparatorChar))?.Replace(Path.DirectorySeparatorChar, '/') ?? "");
        }

        if (sources.Count == 0)
            return OverlayPlan.Blocked(Key, "Lapis GBE has no library for this game's Steam API (architecture or platform).");

        foreach (var folder in folders)
        {
            var prefix = folder.Length == 0 ? "" : folder + "/";

            foreach (var (name, text) in SettingsFor(appId.Value, profile))
                sources.Add(OverlayFileSource.FromText($"{prefix}steam_settings/{name}", text));
        }

        // Settings the game already has are the player's or the game's: not touched
        sources.RemoveAll(s => s.Content != null && !replaced.Contains(s.RelativePath) && File.Exists(Path.Combine(root, s.RelativePath.Replace('/', Path.DirectorySeparatorChar))) && !IsOurs(root, s.RelativePath));

        var safety = OverlayPlan.SafetyFor(protection, OverlaySafety.Automatic);
        var reason = safety == OverlaySafety.Automatic
            ? $"Replaces {sources.Count(s => s.SourcePath != null)} Steam API librar{(sources.Count(s => s.SourcePath != null) == 1 ? "y" : "ies")} and writes steam_settings."
            : $"It has protection or an account requirement ({string.Join(", ", protection.Drm.Concat(protection.AntiCheat).DefaultIfEmpty(protection.Notice ?? "a store notice"))}): an emulator may not run it.";

        return new OverlayPlan(Key, safety, reason, sources.Select(s => new OverlayFileChange(s.RelativePath, replaced.Contains(s.RelativePath))).ToList()) { Profile = profile };
    }

    // A settings file this overlay wrote before is ours to rewrite
    private bool IsOurs(string root, string relative)
        => OverlayLayerWriter.Read(root, Key)?.Files.Any(f => string.Equals(f.Path, relative, StringComparison.Ordinal)) ?? false;

    private static long? AppIdOf(GameEntity game, InstallInspection inspection, string root)
    {
        if (game.CatalogKey.TryGetSteamAppId(out var fromKey))
            return fromKey;

        return inspection.SteamAppId;
    }

    /// <summary>gbe_fork's <c>steam_settings</c> files for <paramref name="profile"/>.</summary>
    public static IReadOnlyList<(string Name, string Text)> SettingsFor(long appId, GameRuntimeProfile profile)
    {
        var files = new List<(string, string)>
        {
            ("steam_appid.txt", appId.ToString(CultureInfo.InvariantCulture) + "\n"),
        };

        var user = new StringBuilder("[user::general]\n");

        if (!string.IsNullOrWhiteSpace(profile.PlayerName))
            user.Append("account_name=").Append(Clean(profile.PlayerName)).Append('\n');

        if (!string.IsNullOrWhiteSpace(profile.SteamId))
            user.Append("account_steamid=").Append(Clean(profile.SteamId)).Append('\n');

        if (!string.IsNullOrWhiteSpace(profile.Language))
            user.Append("language=").Append(Clean(profile.Language)).Append('\n');

        files.Add(("configs.user.ini", user.ToString()));
        files.Add(("configs.app.ini", $"[app::dlcs]\nunlock_all={(profile.UnlockAllDlc ? 1 : 0)}\n"));
        files.Add(("configs.overlay.ini", "[overlay::general]\nenable_experimental_overlay=0\n"));

        if (profile.Sandbox)
            files.Add(("configs.main.ini", "[main::connectivity]\ndisable_networking=1\ndisable_lan_only=1\n"));

        return files;
    }

    private static string Clean(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
