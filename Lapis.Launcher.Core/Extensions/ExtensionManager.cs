using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lapis.Launcher.Core.Overlays;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Core.Extensions;

/// <summary>Where a source's packages come from, which decides how far they are trusted.</summary>
public enum ExtensionOrigin
{
    /// <summary>A folder the player pointed at.</summary>
    Folder,

    /// <summary>A Lapis server the player connected to.</summary>
    Server,

    /// <summary>A paired peer: never installs executable code on its own.</summary>
    Peer,
}

/// <summary>Verifies Ed25519 publisher signatures (Core has no crypto package; the Extensions driver provides one).</summary>
public interface ISignatureVerifier
{
    /// <param name="publicKey">Base64 Ed25519 public key (32 bytes).</param>
    /// <param name="signature">Base64 signature (64 bytes).</param>
    bool Verify(string publicKey, string signature, ReadOnlySpan<byte> message);
}

/// <summary>A publisher whose signed executable packages may be installed (each version still needs approval).</summary>
public sealed record TrustedPublisher(string Key, string Name, DateTime AddedOn);

/// <param name="Folder">Where its files are.</param>
public sealed record InstalledExtension(
    string Id,
    string Version,
    ExtensionKind Kind,
    string DisplayName,
    bool Enabled,
    bool IsExecutable,
    string Folder,
    string SourceKey,
    string? PublisherKey,
    DateTime InstalledOn);

/// <summary>Extensions, approvals and trusted publishers (records.db).</summary>
public interface IExtensionStateStore
{
    Task<IReadOnlyList<InstalledExtension>> ListInstalledAsync(CancellationToken cancellationToken = default);

    /// <summary>Inserts or replaces the installed extension with this id (one version at a time).</summary>
    Task SaveInstalledAsync(InstalledExtension extension, CancellationToken cancellationToken = default);

    Task<bool> RemoveInstalledAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>The <c>{id}@{version}</c> the player approved.</summary>
    Task<IReadOnlySet<string>> ApprovedVersionsAsync(CancellationToken cancellationToken = default);

    Task ApproveAsync(string id, string version, string publisherKey, CancellationToken cancellationToken = default);

    Task<bool> RevokeApprovalAsync(string id, string version, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TrustedPublisher>> TrustedPublishersAsync(CancellationToken cancellationToken = default);

    Task TrustPublisherAsync(string key, string name, CancellationToken cancellationToken = default);

    Task<bool> UntrustPublisherAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>Puts an enabled extension to work (an overlay applier, a Discover provider...) and takes it out again.</summary>
public interface IExtensionActivator
{
    ExtensionKind Kind { get; }

    Task ActivateAsync(InstalledExtension extension, CancellationToken cancellationToken = default);

    Task DeactivateAsync(InstalledExtension extension, CancellationToken cancellationToken = default);
}

public enum InstallOutcome
{
    Installed,

    /// <summary>Signed by a trusted publisher and intact; waiting for the player to approve this version.</summary>
    NeedsApproval,

    /// <summary>Not installed: it failed a check.</summary>
    Refused,

    /// <summary>Not installed: the source or the disk failed.</summary>
    Failed,
}

public sealed record InstallResult(InstallOutcome Outcome, string Reason, InstalledExtension? Extension = null);

/// <summary>A package from a source, with where it came from.</summary>
public sealed record AvailableExtension(string SourceKey, string SourceName, ExtensionOrigin Origin, ExtensionManifest Manifest);

/// <summary>A verified package waiting for approval.</summary>
public sealed record PendingExtension(string SourceKey, ExtensionManifest Manifest, string Reason);

/// <summary>The bytes a publisher signs: the manifest's identity, publisher and every file's hash, in one fixed order.</summary>
public static class ExtensionManifestCanonical
{
    public const string Header = "lapis-ext-v1";

    public static byte[] Bytes(ExtensionManifest manifest)
    {
        var text = new StringBuilder();
        text.Append(Header).Append('\n');
        text.Append("id\t").Append(manifest.Id).Append('\n');
        text.Append("version\t").Append(manifest.Version).Append('\n');
        text.Append("kind\t").Append(manifest.Kind.ToString().ToLowerInvariant()).Append('\n');
        text.Append("name\t").Append(manifest.DisplayName).Append('\n');
        text.Append("publisher\t").Append(manifest.PublisherKey ?? "").Append('\n');

        foreach (var platform in manifest.Platforms.Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal))
            text.Append("platform\t").Append(platform).Append('\n');

        foreach (var entry in manifest.EntryPoints.Order(StringComparer.Ordinal))
            text.Append("entry\t").Append(entry).Append('\n');

        foreach (var file in manifest.Files.OrderBy(f => f.Path, Utf8Order.Instance))
            text.Append("file\t").Append(file.Size).Append('\t').Append(file.Blake3.ToLowerInvariant()).Append('\t').Append(file.Path).Append('\n');

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private sealed class Utf8Order : IComparer<string>
    {
        public static readonly Utf8Order Instance = new();

        public int Compare(string? x, string? y) => Encoding.UTF8.GetBytes(x ?? "").AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y ?? ""));
    }
}

/// <summary>
/// Installs, enables and removes extensions: Overlay appliers, Discover providers, manifest sources, config
/// presets and the rest. A package is downloaded into staging, every file hashed (BLAKE3) and compared with its
/// manifest, and only then judged by <see cref="ExtensionTrust"/>: <b>data-only</b> packages install on the hashes
/// alone; <b>executable</b> packages (overlay DLLs, tools, plugins) also need a trusted publisher's valid Ed25519
/// signature <i>and</i> the player's approval of that exact version, recorded in records.db, and are checked again
/// whenever they're enabled. Nothing executable is ever installed or enabled on a peer's word.
/// </summary>
public sealed class ExtensionManager(
    IEnumerable<IExtensionSource> sources,
    IExtensionStateStore store,
    IFileHasher hasher,
    ISignatureVerifier verifier,
    string root,
    IEnumerable<IExtensionActivator>? activators = null,
    ILogger<ExtensionManager>? logger = null,
    string? platform = null)
{
    public const int MaxFiles = 5000;
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly IReadOnlyList<IExtensionActivator> _activators = (activators ?? []).ToList();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _platform = platform ?? (OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux");

    private string PendingRoot => Path.Combine(root, ".pending");

    private string StagingRoot => Path.Combine(root, ".staging");

    /// <summary>Every source's packages that suit this platform; a source that fails is logged and skipped.</summary>
    public async Task<IReadOnlyList<AvailableExtension>> ListAvailableAsync(CancellationToken cancellationToken = default)
    {
        var all = new List<AvailableExtension>();

        foreach (var source in sources)
            try
            {
                foreach (var manifest in await source.ListAsync(cancellationToken))
                    if (SuitsPlatform(manifest) && ValidateManifest(manifest) == null)
                        all.Add(new AvailableExtension(source.Key, source.DisplayName, source.Origin, manifest));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "[Extensions] {Source} couldn't be listed", source.Key);
            }

        return all;
    }

    public Task<IReadOnlyList<InstalledExtension>> ListInstalledAsync(CancellationToken cancellationToken = default) => store.ListInstalledAsync(cancellationToken);

    public async Task<InstallResult> InstallAsync(string sourceKey, ExtensionManifest manifest, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (ValidateManifest(manifest) is { } problem)
                return new(InstallOutcome.Refused, problem);

            if (!SuitsPlatform(manifest))
                return new(InstallOutcome.Refused, $"It isn't for {_platform}.");

            var source = sources.FirstOrDefault(s => s.Key == sourceKey);

            if (source == null)
                return new(InstallOutcome.Failed, "That source isn't available.");

            var staging = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);

            try
            {
                if (!await source.DownloadAsync(manifest, staging, cancellationToken))
                    return new(InstallOutcome.Failed, "The source couldn't deliver the package.");

                var judged = await JudgeAsync(manifest, staging, source.Origin, cancellationToken);

                switch (judged.Decision)
                {
                    case ExtensionTrustDecision.Refuse:
                        return new(InstallOutcome.Refused, judged.Reason);

                    case ExtensionTrustDecision.NeedsApproval:
                        KeepPending(sourceKey, manifest, staging, judged.Reason);
                        staging = "";
                        return new(InstallOutcome.NeedsApproval, judged.Reason);

                    default:
                        var installed = await CommitAsync(sourceKey, manifest, staging, cancellationToken);
                        staging = "";
                        return new(InstallOutcome.Installed, judged.Reason, installed);
                }
            }
            finally
            {
                if (staging.Length > 0)
                    TryDelete(staging);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            logger?.LogWarning(ex, "[Extensions] {Id} couldn't be installed", manifest.Id);
            return new(InstallOutcome.Failed, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Packages that were intact and signed by a trusted publisher and wait for approval.</summary>
    public IReadOnlyList<PendingExtension> Pending()
    {
        if (!Directory.Exists(PendingRoot))
            return [];

        var pending = new List<PendingExtension>();

        foreach (var folder in Directory.EnumerateDirectories(PendingRoot))
            try
            {
                var meta = JsonSerializer.Deserialize<PendingMeta>(File.ReadAllText(Path.Combine(folder, "pending.json")), Json);

                if (meta?.Manifest != null)
                    pending.Add(new PendingExtension(meta.SourceKey, meta.Manifest, meta.Reason));
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // A broken entry isn't listed
            }

        return pending;
    }

    /// <summary>The player approves <paramref name="id"/> at <paramref name="version"/>; it is checked once more and installed.</summary>
    public async Task<InstallResult> ApproveAsync(string id, string version, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var pending = PendingFolder(id, version);
            var meta = File.Exists(Path.Combine(pending, "pending.json")) ? JsonSerializer.Deserialize<PendingMeta>(File.ReadAllText(Path.Combine(pending, "pending.json")), Json) : null;

            if (meta?.Manifest is not { } manifest || manifest.PublisherKey == null)
                return new(InstallOutcome.Failed, "Nothing is waiting for approval for that version.");

            await store.ApproveAsync(manifest.Id, manifest.Version, manifest.PublisherKey, cancellationToken);

            // The files sat on disk since they were checked: check them again before they count
            var files = Path.Combine(pending, "files");
            var source = sources.FirstOrDefault(s => s.Key == meta.SourceKey);
            var judged = await JudgeAsync(manifest, files, source?.Origin ?? ExtensionOrigin.Peer, cancellationToken);

            if (judged.Decision != ExtensionTrustDecision.Allow)
            {
                TryDelete(pending);
                return new(InstallOutcome.Refused, judged.Reason);
            }

            var installed = await CommitAsync(meta.SourceKey, manifest, files, cancellationToken);
            TryDelete(pending);
            return new(InstallOutcome.Installed, judged.Reason, installed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(InstallOutcome.Failed, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task RejectPendingAsync(string id, string version)
    {
        TryDelete(PendingFolder(id, version));
        return Task.CompletedTask;
    }

    /// <summary>Enables or disables an installed extension. Enabling one that runs code re-checks its files, publisher and approval first.</summary>
    public async Task<InstallResult> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var installed = (await store.ListInstalledAsync(cancellationToken)).FirstOrDefault(e => e.Id == id);

            if (installed == null)
                return new(InstallOutcome.Failed, "It isn't installed.");

            if (enabled && installed.IsExecutable)
            {
                var check = await VerifyInstalledCoreAsync(installed, cancellationToken);

                if (check.Decision != ExtensionTrustDecision.Allow)
                    return new(InstallOutcome.Refused, check.Reason, installed);
            }

            var updated = installed with { Enabled = enabled };
            await store.SaveInstalledAsync(updated, cancellationToken);
            await ActivateAsync(updated, enabled, cancellationToken);
            return new(InstallOutcome.Installed, enabled ? "Enabled." : "Disabled.", updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Whether an installed extension's files still match its manifest and (for code) its signature and approval.</summary>
    public async Task<ExtensionTrustResult> VerifyInstalledAsync(string id, CancellationToken cancellationToken = default)
    {
        var installed = (await store.ListInstalledAsync(cancellationToken)).FirstOrDefault(e => e.Id == id);
        return installed == null ? new(ExtensionTrustDecision.Refuse, "It isn't installed.") : await VerifyInstalledCoreAsync(installed, cancellationToken);
    }

    public async Task<bool> UninstallAsync(string id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var installed = (await store.ListInstalledAsync(cancellationToken)).FirstOrDefault(e => e.Id == id);

            if (installed == null)
                return false;

            await ActivateAsync(installed, false, cancellationToken);
            await store.RemoveInstalledAsync(id, cancellationToken);
            TryDelete(installed.Folder);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>At startup: every enabled extension is checked and activated; one that fails its checks is disabled (never activated).</summary>
    public async Task<IReadOnlyList<string>> ActivateEnabledAsync(CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();

        foreach (var installed in await store.ListInstalledAsync(cancellationToken))
        {
            if (!installed.Enabled)
                continue;

            var check = await VerifyInstalledCoreAsync(installed, cancellationToken);

            if (check.Decision != ExtensionTrustDecision.Allow)
            {
                await store.SaveInstalledAsync(installed with { Enabled = false }, cancellationToken);
                problems.Add($"{installed.DisplayName}: {check.Reason}");
                logger?.LogWarning("[Extensions] {Id} was disabled: {Reason}", installed.Id, check.Reason);
                continue;
            }

            await ActivateAsync(installed, true, cancellationToken);
        }

        return problems;
    }

    // ----- Checks -----

    /// <summary>Hashes the folder's files and applies <see cref="ExtensionTrust"/>.</summary>
    private async Task<ExtensionTrustResult> JudgeAsync(ExtensionManifest manifest, string folder, ExtensionOrigin origin, CancellationToken ct)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories) : [])
        {
            var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
            var (hash, _) = await hasher.HashFileAsync(file, ct);
            hashes[relative] = hash;
        }

        var signatureValid = false;

        if (!string.IsNullOrEmpty(manifest.PublisherKey) && !string.IsNullOrEmpty(manifest.Signature))
            try
            {
                signatureValid = verifier.Verify(manifest.PublisherKey, manifest.Signature, ExtensionManifestCanonical.Bytes(manifest));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                signatureValid = false;
            }

        var trusted = (await store.TrustedPublishersAsync(ct)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var approved = await store.ApprovedVersionsAsync(ct);
        var result = ExtensionTrust.Evaluate(manifest, hashes, trusted, signatureValid, approved);

        // A peer's word never activates code by itself: approval is the player's, recorded here
        if (origin == ExtensionOrigin.Peer && manifest.IsExecutable && result.Decision == ExtensionTrustDecision.Allow && !approved.Contains(ExtensionTrust.ApprovalKey(manifest)))
            return new(ExtensionTrustDecision.NeedsApproval, "From a peer: approve this version to install it");

        return result;
    }

    private async Task<ExtensionTrustResult> VerifyInstalledCoreAsync(InstalledExtension installed, CancellationToken ct)
    {
        var manifestFile = Path.Combine(installed.Folder, "manifest.json");

        if (!File.Exists(manifestFile))
            return new(ExtensionTrustDecision.Refuse, "Its manifest is missing.");

        ExtensionManifest? manifest;

        try
        {
            manifest = JsonSerializer.Deserialize<ExtensionManifest>(File.ReadAllText(manifestFile), Json);
        }
        catch (JsonException)
        {
            return new(ExtensionTrustDecision.Refuse, "Its manifest is unreadable.");
        }

        if (manifest == null)
            return new(ExtensionTrustDecision.Refuse, "Its manifest is unreadable.");

        var files = Path.Combine(installed.Folder, "files");
        var origin = sources.FirstOrDefault(s => s.Key == installed.SourceKey)?.Origin ?? ExtensionOrigin.Folder;
        var judged = await JudgeAsync(manifest, files, origin, ct);

        // Verified files of a version the player already approved are Allow; anything else isn't
        return judged;
    }

    private bool SuitsPlatform(ExtensionManifest manifest) => manifest.Platforms.Count == 0 || manifest.Platforms.Contains(_platform, StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when the manifest is well-formed: a safe id, bounded relative paths, hashes of the right shape.</summary>
    public static string? ValidateManifest(ExtensionManifest manifest)
    {
        if (string.IsNullOrEmpty(manifest.Id) || manifest.Id.Length > 64 || !manifest.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            return "Its id isn't valid.";

        if (string.IsNullOrWhiteSpace(manifest.Version) || manifest.Version.Length > 64 || manifest.Version.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+' or '_')))
            return "Its version isn't valid.";

        if (manifest.Files.Count > MaxFiles || manifest.Files.Sum(f => f.Size) > MaxBytes)
            return "It's larger than an extension may be.";

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in manifest.Files)
        {
            if (!IsSafeRelativePath(file.Path))
                return $"'{file.Path}' isn't a safe path.";

            if (!seen.Add(file.Path))
                return $"'{file.Path}' is listed twice.";

            if (file.Size < 0 || file.Blake3.Length != 64 || !file.Blake3.All(Uri.IsHexDigit))
                return $"'{file.Path}' has no valid hash.";
        }

        foreach (var entry in manifest.EntryPoints)
            if (!seen.Contains(entry))
                return $"The entry point '{entry}' isn't one of its files.";

        return null;
    }

    public static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240 || Path.IsPathRooted(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl))
            return false;

        return path.Split('/').All(part => part.Length > 0 && part is not ("." or "..") && !part.EndsWith('.') && !part.EndsWith(' '));
    }

    // ----- Disk -----

    private void KeepPending(string sourceKey, ExtensionManifest manifest, string staging, string reason)
    {
        var target = PendingFolder(manifest.Id, manifest.Version);
        TryDelete(target);
        Directory.CreateDirectory(target);
        Directory.Move(staging, Path.Combine(target, "files"));
        File.WriteAllText(Path.Combine(target, "pending.json"), JsonSerializer.Serialize(new PendingMeta(sourceKey, manifest, reason), Json));
    }

    private async Task<InstalledExtension> CommitAsync(string sourceKey, ExtensionManifest manifest, string files, CancellationToken ct)
    {
        var folder = Path.Combine(root, manifest.Id, manifest.Version);
        TryDelete(Path.Combine(root, manifest.Id));
        Directory.CreateDirectory(folder);
        Directory.Move(files, Path.Combine(folder, "files"));
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(manifest, Json));

        var installed = new InstalledExtension(manifest.Id, manifest.Version, manifest.Kind, manifest.DisplayName, Enabled: false, manifest.IsExecutable, folder, sourceKey, manifest.PublisherKey, DateTime.UtcNow);
        await store.SaveInstalledAsync(installed, ct);

        // Data-only packages (presets, source configs) are on from the start; code is enabled by the player, after the checks
        if (!manifest.IsExecutable)
        {
            installed = installed with { Enabled = true };
            await store.SaveInstalledAsync(installed, ct);
            await ActivateAsync(installed, true, ct);
        }

        return installed;
    }

    private async Task ActivateAsync(InstalledExtension extension, bool activate, CancellationToken ct)
    {
        foreach (var activator in _activators.Where(a => a.Kind == extension.Kind))
            try
            {
                if (activate)
                    await activator.ActivateAsync(extension, ct);
                else
                    await activator.DeactivateAsync(extension, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "[Extensions] {Id} couldn't be {Action}", extension.Id, activate ? "activated" : "deactivated");
            }
    }

    private string PendingFolder(string id, string version) => Path.Combine(PendingRoot, $"{id}@{version}");

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next clean-up
        }
    }

    private sealed record PendingMeta(string SourceKey, ExtensionManifest Manifest, string Reason);
}
