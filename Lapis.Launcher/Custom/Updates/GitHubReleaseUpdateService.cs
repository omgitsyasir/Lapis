using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Lapis.Custom.Contracts;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Updates;

public enum UpdateCheckStatus
{
    /// <summary>Not checked yet.</summary>
    Unknown,

    /// <summary>The latest release isn't newer than this build.</summary>
    UpToDate,

    /// <summary>A newer release is out (<see cref="UpdateCheckResult.Installer"/> may still be null).</summary>
    Available,

    /// <summary>The repository has no published release, or its latest tag isn't a version.</summary>
    NoRelease,

    /// <summary>GitHub couldn't be reached or answered with an error (offline, rate limited).</summary>
    Failed,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string Message,
    LapisSemVer? Current = null,
    GitHubRelease? Release = null,
    GitHubReleaseAsset? Installer = null,
    DateTimeOffset? CheckedAt = null,
    string? BuildLabel = null)
{
    /// <summary>What was found, for the card: <c>v0.3.0</c>, or <c>dev 6219656e</c> on the Dev channel.</summary>
    public string AvailableLabel => BuildLabel ?? (Release?.Version is { } v ? $"v{v}" : Release?.TagName ?? string.Empty);

    public static readonly UpdateCheckResult NotChecked = new(UpdateCheckStatus.Unknown, string.Empty);

    /// <summary>A newer release with a Windows installer this launcher can run.</summary>
    public bool CanInstall => Status == UpdateCheckStatus.Available && Installer != null;
}

/// <summary>
/// Lapis's own updater: reads the latest release of the configured GitHub repository
/// (<see cref="LapisUpdateSettings"/>), compares its tag with this build's Lapis version
/// (<see cref="LapisVersionInfo.Version"/>, not the assembly's LANCommander base version), downloads its
/// <c>Lapis-Setup-*-win-x64.exe</c> into <c>%TEMP%\LapisUpdate\</c> (checked against its <c>.sha256</c> asset when
/// the release has one) and runs it silently, which closes this launcher, upgrades the install in place and
/// starts the new one. Checks never throw: offline or rate limited is <see cref="UpdateCheckStatus.Failed"/>.
/// Apart from upstream's launcher updater, which installs the build the connected server offers.
/// </summary>
public sealed class GitHubReleaseUpdateService
{
    public const string HttpClientName = "LapisUpdates";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The folder updates are downloaded into: only installers, cleared before each download.</summary>
    public static string DefaultDownloadDirectory => Path.Combine(Path.GetTempPath(), "LapisUpdate");

    /// <summary>
    /// Arguments for the downloaded installer: no wizard, close running copies (forcibly if one won't close, since
    /// with message boxes suppressed setup would otherwise give up) and restart them, and
    /// <c>/relaunch=1</c> so <c>Lapis.iss</c> starts the updated launcher even when this one has already exited.
    /// </summary>
    public static readonly string[] InstallerArguments =
        ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/FORCECLOSEAPPLICATIONS", "/RESTARTAPPLICATIONS", "/relaunch=1"];

    private readonly Func<HttpClient> _http;
    private readonly LapisUpdateSettings _settings;
    private readonly ILogger? _logger;
    private readonly string _currentVersion;
    private readonly string _downloadDirectory;
    private readonly string _installDirectory;
    private readonly SemaphoreSlim _checking = new(1, 1);

    public GitHubReleaseUpdateService(Func<HttpClient> http, LapisUpdateSettings settings, ILogger<GitHubReleaseUpdateService>? logger = null,
        string? currentVersion = null, string? downloadDirectory = null, string? installDirectory = null)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
        _currentVersion = currentVersion ?? LapisVersionInfo.Version;
        _downloadDirectory = downloadDirectory ?? DefaultDownloadDirectory;
        _installDirectory = installDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>The last check's result.</summary>
    public UpdateCheckResult Latest { get; private set; } = UpdateCheckResult.NotChecked;

    /// <summary>Raised (on any thread) after each check.</summary>
    public event EventHandler? Changed;

    public LapisSemVer? CurrentVersion => LapisSemVer.TryParse(_currentVersion);

    public string CurrentVersionText => _currentVersion;

    public string Repository => _settings.Repository;

    /// <summary>The repository's releases page, for a release with no installer or a portable copy.</summary>
    public string ReleasesUrl => $"https://github.com/{Repository}/releases";

    /// <summary>
    /// This launcher was installed by <c>Lapis.iss</c> (its uninstaller is beside the executable), so the setup
    /// can upgrade it in place. A portable copy (the zip) is pointed at the release page instead.
    /// </summary>
    public bool IsInstalledCopy => OperatingSystem.IsWindows() && File.Exists(Path.Combine(_installDirectory, "unins000.exe"));

    /// <summary>Looks for a newer release once, a little after startup, if the player wants that. Never blocks or throws.</summary>
    public void StartBackgroundCheck(TimeSpan? delay = null)
    {
        if (!_settings.CheckOnStartup)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay ?? TimeSpan.FromSeconds(15));
                await CheckAsync();
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "[Updates] Background update check failed");
            }
        });
    }

    /// <summary>Asks GitHub for the latest release and compares it with this build. Never throws (but honours cancellation).</summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        await _checking.WaitAsync(cancellationToken);

        try
        {
            var result = await CheckCoreAsync(cancellationToken) with { CheckedAt = DateTimeOffset.Now };
            Latest = result;
            Changed?.Invoke(this, EventArgs.Empty);
            return result;
        }
        finally
        {
            _checking.Release();
        }
    }

    private async Task<UpdateCheckResult> CheckCoreAsync(CancellationToken cancellationToken)
    {
        var current = CurrentVersion;
        var repository = Repository;
        var dev = _settings.Channel == UpdateChannel.Dev;

        try
        {
            // The client has no timeout of its own (installers are large); a check gets 20 s
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CheckTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, dev ? $"https://api.github.com/repos/{repository}/releases/tags/{DevBuilds.Tag}" : $"https://api.github.com/repos/{repository}/releases/latest");
            using var response = await _http().SendAsync(request, timeout.Token);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateCheckStatus.NoRelease, $"{repository} has no published release yet.", current);

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogInformation("[Updates] GitHub answered {Status} for {Repository}'s latest release", (int)response.StatusCode, repository);
                return new(UpdateCheckStatus.Failed, $"Could not check for updates (GitHub answered {(int)response.StatusCode}).", current);
            }

            var release = GitHubReleaseParser.Parse(await response.Content.ReadAsStringAsync(timeout.Token));

            if (dev)
                return CheckDev(release, current);

            if (release == null || release.Draft || release.Version is not { } available)
                return new(UpdateCheckStatus.NoRelease, "The latest release isn't a Lapis version.", current, release);

            if (current != null && !(available > current))
                return new(UpdateCheckStatus.UpToDate, $"Lapis is up to date (latest release v{available}).", current, release);

            var installer = UpdateAssetSelector.SelectInstaller(release);

            return new(UpdateCheckStatus.Available,
                installer != null ? $"Lapis v{available} is available." : $"Lapis v{available} is available, but the release has no Windows installer.",
                current, release, installer);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Offline, DNS, TLS, timeouts: never an error the player has to deal with
            _logger?.LogDebug(ex, "[Updates] Could not reach GitHub for {Repository}", repository);
            return new(UpdateCheckStatus.Failed, "Could not check for updates (offline?).", current);
        }
    }

    /// <summary>
    /// The Dev channel: <c>dev-latest</c> keeps one tag, so it's offered whenever its commit isn't the one this build
    /// was made from (a build that doesn't know its commit is offered it too).
    /// </summary>
    private UpdateCheckResult CheckDev(GitHubRelease? release, LapisSemVer? current)
    {
        if (release == null || release.Draft || !string.Equals(release.TagName, DevBuilds.Tag, StringComparison.OrdinalIgnoreCase))
            return new(UpdateCheckStatus.NoRelease, $"{Repository} has no {DevBuilds.Tag} build yet.", current, release);

        var commit = DevBuilds.CommitOfRelease(release);
        var label = DevBuilds.Label(commit);

        if (!DevBuilds.IsDifferent(DevBuilds.CommitOfVersion(_currentVersion), commit))
            return new(UpdateCheckStatus.UpToDate, $"Lapis is up to date ({label}).", current, release, BuildLabel: label);

        var installer = UpdateAssetSelector.SelectInstaller(release);

        return new(UpdateCheckStatus.Available,
            installer != null ? $"Lapis {label} is available." : $"Lapis {label} is available, but the build has no Windows installer.",
            current, release, installer, BuildLabel: label);
    }

    /// <summary>
    /// Downloads the result's installer into the download folder and checks it against the release's
    /// <c>.sha256</c> asset, if any. Returns the installer's path; throws when the download or the check fails
    /// (and deletes what it downloaded).
    /// </summary>
    public async Task<string> DownloadAsync(UpdateCheckResult result, IProgress<(long Received, long Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!result.CanInstall || result.Release is not { } release || result.Installer is not { } installer)
            throw new InvalidOperationException("There's no installer to download.");

        // The name comes from GitHub: it must be a plain file name, and the URL https
        var fileName = Path.GetFileName(installer.Name);
        if (fileName != installer.Name || fileName.Length == 0 || !Uri.TryCreate(installer.DownloadUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"The release's installer ({installer.Name}) can't be downloaded safely.");

        string? expected = null;
        if (UpdateAssetSelector.SelectChecksum(release, installer) is { } checksumAsset)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CheckTimeout);
            var text = await _http().GetStringAsync(checksumAsset.DownloadUrl, timeout.Token);
            expected = UpdateAssetSelector.ParseChecksum(text, installer.Name)
                ?? throw new InvalidDataException($"{checksumAsset.Name} doesn't hold a SHA-256 hash.");
        }

        ClearDownloadDirectory();
        Directory.CreateDirectory(_downloadDirectory);

        var path = Path.Combine(_downloadDirectory, fileName);
        var partial = path + ".part";

        try
        {
            using (var response = await _http().GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength ?? installer.Size;

                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long received = 0;
                int read;

                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    progress?.Report((received, total));
                }
            }

            if (expected != null && !await VerifySha256Async(partial, expected, cancellationToken))
                throw new InvalidDataException($"{installer.Name} doesn't match its published SHA-256 checksum; it was deleted.");

            File.Move(partial, path, overwrite: true);
            _logger?.LogInformation("[Updates] Downloaded {Installer} ({Checked})", installer.Name, expected != null ? "SHA-256 verified" : "no checksum published");
            return path;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Whether the file's SHA-256 is <paramref name="expectedHex"/> (any case).</summary>
    public static async Task<bool> VerifySha256Async(string path, string expectedHex, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return string.Equals(Convert.ToHexString(hash), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Starts the downloaded installer silently. The caller exits the launcher right after.</summary>
    public Process? StartInstaller(string installerPath)
    {
        var start = new ProcessStartInfo(installerPath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(installerPath)!,
        };

        foreach (var argument in InstallerArguments)
            start.ArgumentList.Add(argument);

        start.ArgumentList.Add("/LOG=" + Path.Combine(_downloadDirectory, "setup.log"));

        _logger?.LogInformation("[Updates] Running {Installer}", installerPath);
        return Process.Start(start);
    }

    /// <summary>Removes earlier downloads (only files: the folder is the updater's own).</summary>
    private void ClearDownloadDirectory()
    {
        if (!Directory.Exists(_downloadDirectory))
            return;

        foreach (var file in Directory.EnumerateFiles(_downloadDirectory))
            TryDelete(file);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // In use (an installer still running) or gone
        }
    }
}
