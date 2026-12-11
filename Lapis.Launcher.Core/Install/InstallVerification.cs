using Lapis.Launcher.Core.Acquisition;
using Lapis.Launcher.Core.Catalog;

namespace Lapis.Launcher.Core.Install;

public enum VerificationStatus
{
    /// <summary>The base layer's files hash to the recorded <c>lapis-tree-v1</c> root.</summary>
    Verified,

    /// <summary>They don't: <see cref="VerificationResult.Added"/>, <see cref="VerificationResult.Removed"/> and <see cref="VerificationResult.Changed"/> say how.</summary>
    Mismatch,

    /// <summary>Nothing recorded to compare with (never hashed).</summary>
    NoBaseline,

    FolderMissing,

    /// <summary>It couldn't be hashed (unreadable files, invalid names).</summary>
    Failed,
}

/// <param name="Expected">The recorded root (records.db, else <c>lapis_tree.json</c>).</param>
/// <param name="Actual">The root of the folder now, its overlay layers taken out.</param>
/// <param name="OverlayFiles">How many overlay files were left out of the comparison (replaced files count as their originals).</param>
public sealed record VerificationResult(
    VerificationStatus Status,
    string? Expected,
    string? Actual,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Changed,
    int OverlayFiles,
    string? Message)
{
    public bool IsOk => Status == VerificationStatus.Verified;

    public static VerificationResult Of(VerificationStatus status, string message, string? expected = null, string? actual = null)
        => new(status, expected, actual, [], [], [], 0, message);
}

public sealed record VerifyOptions
{
    /// <summary>When nothing was recorded, record what's there now as the baseline.</summary>
    public bool RecordBaselineIfMissing { get; init; }
}

/// <summary>
/// Checks a game's files against the hash recorded for them, offline, with no server. The base layer is
/// compared as it was fingerprinted: an overlay's files (an emulator's DLLs, its settings) are taken out, so a
/// game with an overlay still verifies as the base peers share.
/// </summary>
public interface IInstallVerifier
{
    Task<VerificationResult> VerifyAsync(GameEntity game, VerifyOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Verifies a game and settles what it means for the record: a mismatch makes it <see cref="GameState.Broken"/>
/// (with the reason) when asked; a clean check puts a broken game back. Backs <c>CanVerifyTreeHash</c>.
/// </summary>
public sealed class InstallVerificationService(IInstallVerifier verifier, ICatalogService catalog, IGameRecordRegistrar registrar)
{
    public async Task<VerificationResult?> VerifyAsync(Guid recordId, bool markBroken = false, VerifyOptions? options = null, CancellationToken cancellationToken = default)
    {
        var game = await catalog.GetAsync(recordId, cancellationToken).ConfigureAwait(false);

        if (game == null)
            return null;

        var result = await verifier.VerifyAsync(game, options, cancellationToken).ConfigureAwait(false);

        if (game.State is GameState.Running or GameState.Queued or GameState.Transferring)
            return result;

        if (markBroken && result.Status is VerificationStatus.Mismatch or VerificationStatus.FolderMissing && game.State != GameState.Broken)
        {
            await registrar.SetStateAsync(recordId, GameState.Broken, Summarize(result), cancellationToken).ConfigureAwait(false);
        }
        else if (result.IsOk && game.State == GameState.Broken)
        {
            await registrar.SetStateAsync(recordId, GameState.Installed, null, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public static string Summarize(VerificationResult result)
        => result.Status switch
        {
            VerificationStatus.Verified => "Files match their fingerprint.",
            VerificationStatus.FolderMissing => result.Message ?? "The game's folder is gone.",
            VerificationStatus.Mismatch => $"{result.Changed.Count} changed, {result.Removed.Count} missing, {result.Added.Count} extra file(s)."
                                           + (result.Changed.Concat(result.Removed).FirstOrDefault() is { } first ? $" First: {first}." : ""),
            _ => result.Message ?? result.Status.ToString(),
        };
}
