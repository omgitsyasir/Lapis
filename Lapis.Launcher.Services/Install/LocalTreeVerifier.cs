using Lapis.Launcher.Core.Catalog;
using Lapis.Launcher.Core.Install;
using Lapis.Launcher.Core.Overlays;
using Lapis.Launcher.Services.Custom.TreeHash;

namespace Lapis.Launcher.Services.Install;

/// <summary>
/// Verifies a game's base layer against its recorded <c>lapis-tree-v1</c> root, offline: rehashes the folder
/// (never trusting timestamps), takes any overlay layer out (an added file is dropped, a replaced one counts as
/// the original it replaced, as <see cref="OverlayManifest"/> records it), and compares the result with the root
/// in records.db (else <c>lapis_tree.json</c>). So a game with the Lapis GBE overlay on it verifies as the base
/// every peer shares, and what an overlay never touched is still checked.
/// </summary>
public sealed class LocalTreeVerifier(TreeHashService trees) : IInstallVerifier
{
    public async Task<VerificationResult> VerifyAsync(GameEntity game, VerifyOptions? options = null, CancellationToken cancellationToken = default)
    {
        var root = game.Install?.Directory;

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return VerificationResult.Of(VerificationStatus.FolderMissing, $"{game.Title}'s folder isn't there{(root == null ? "" : $": {root}")}.");

        var recorded = await trees.ReadAsync(root, cancellationToken).ConfigureAwait(false);
        var expected = !string.IsNullOrEmpty(game.Install?.TreeHash) ? game.Install!.TreeHash : recorded?.Root;

        LapisTree actual;

        try
        {
            actual = await trees.ComputeAsync(root, new TreeHashOptions { Exclude = recorded?.Exclude ?? [], MaxParallelism = 2 }, cancellationToken).ConfigureAwait(false);
        }
        catch (TreeHashException ex)
        {
            return VerificationResult.Of(VerificationStatus.Failed, ex.Message, expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VerificationResult.Of(VerificationStatus.Failed, ex.Message, expected);
        }

        var overlayFiles = 0;
        var entries = actual.Entries.ToList();

        foreach (var manifest in OverlayLayerWriter.ReadAll(root))
        {
            foreach (var file in manifest.Files)
            {
                overlayFiles++;

                var at = entries.FindIndex(e => string.Equals(e.Path, file.Path, StringComparison.Ordinal));

                if (!file.Replaced)
                {
                    if (at >= 0)
                        entries.RemoveAt(at);

                    continue;
                }

                if (file.OriginalBlake3 == null || file.OriginalSize == null)
                    continue;

                var original = new LapisTreeEntry { Path = file.Path, Size = file.OriginalSize.Value, Blake3 = file.OriginalBlake3 };

                if (at >= 0)
                    entries[at] = original;
                else
                    entries.Add(original);
            }
        }

        entries.Sort((a, b) => LapisTreeSpec.CompareUtf8(a.Path, b.Path));

        var baseRoot = LapisTreeSpec.ComputeRoot(entries.Select(e => e.ToTreeEntry()), actual.Exclude);

        if (expected == null)
            return new VerificationResult(VerificationStatus.NoBaseline, null, baseRoot, [], [], [], overlayFiles, "No fingerprint was recorded for these files yet.");

        if (string.Equals(expected, baseRoot, StringComparison.Ordinal))
            return new VerificationResult(VerificationStatus.Verified, expected, baseRoot, [], [], [], overlayFiles, null);

        var diff = recorded == null
            ? new TreeDiff([], [], [])
            : TreeHashService.Compare(recorded, new LapisTree { Entries = entries });

        return new VerificationResult(
            VerificationStatus.Mismatch, expected, baseRoot, diff.Added, diff.Removed, diff.Changed, overlayFiles,
            recorded == null ? "The files differ from the recorded fingerprint (no lapis_tree.json to say which)." : null);
    }
}
