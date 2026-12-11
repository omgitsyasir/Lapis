namespace Lapis.Launcher.Core.Extensions;

public enum ExtensionTrustDecision
{
    /// <summary>Install it.</summary>
    Allow,

    /// <summary>Signed by a trusted publisher; install once the player approves this version.</summary>
    NeedsApproval,

    /// <summary>Never install (a file doesn't match its hash, an unsigned or untrusted executable).</summary>
    Refuse,
}

public sealed record ExtensionTrustResult(ExtensionTrustDecision Decision, string Reason);

/// <summary>
/// Whether an extension may be installed. Data-only packages need every file to match its hash; anything
/// executable also needs a trusted publisher's valid signature <b>and</b> the player's approval of that exact
/// version. Executables are never installed automatically from a peer.
/// </summary>
public static class ExtensionTrust
{
    /// <param name="fileHashes">The BLAKE3 hex of each downloaded file, by path (what was actually received).</param>
    /// <param name="trustedPublishers">Public keys the player trusts.</param>
    /// <param name="signatureValid">Whether <see cref="ExtensionManifest.Signature"/> verifies against <see cref="ExtensionManifest.PublisherKey"/>.</param>
    /// <param name="approvedVersions"><c>{id}@{version}</c> the player approved.</param>
    public static ExtensionTrustResult Evaluate(
        ExtensionManifest manifest,
        IReadOnlyDictionary<string, string> fileHashes,
        IReadOnlySet<string> trustedPublishers,
        bool signatureValid,
        IReadOnlySet<string> approvedVersions)
    {
        foreach (var file in manifest.Files)
        {
            if (!fileHashes.TryGetValue(file.Path, out var hash))
                return new(ExtensionTrustDecision.Refuse, $"{file.Path} is missing");

            if (!string.Equals(hash, file.Blake3, StringComparison.OrdinalIgnoreCase))
                return new(ExtensionTrustDecision.Refuse, $"{file.Path} doesn't match its hash");
        }

        if (fileHashes.Keys.Except(manifest.Files.Select(f => f.Path), StringComparer.Ordinal).FirstOrDefault() is { } extra)
            return new(ExtensionTrustDecision.Refuse, $"{extra} isn't listed in the manifest");

        if (!manifest.IsExecutable)
            return new(ExtensionTrustDecision.Allow, "Data only; every file matches its hash");

        if (string.IsNullOrEmpty(manifest.PublisherKey) || string.IsNullOrEmpty(manifest.Signature))
            return new(ExtensionTrustDecision.Refuse, "Runs code but isn't signed");

        if (!trustedPublishers.Contains(manifest.PublisherKey))
            return new(ExtensionTrustDecision.Refuse, "Runs code and its publisher isn't trusted");

        if (!signatureValid)
            return new(ExtensionTrustDecision.Refuse, "Its signature doesn't verify");

        return approvedVersions.Contains(ApprovalKey(manifest))
            ? new(ExtensionTrustDecision.Allow, "Signed by a trusted publisher; this version was approved")
            : new(ExtensionTrustDecision.NeedsApproval, "Signed by a trusted publisher; approve this version to install it");
    }

    public static string ApprovalKey(ExtensionManifest manifest) => $"{manifest.Id}@{manifest.Version}";
}
