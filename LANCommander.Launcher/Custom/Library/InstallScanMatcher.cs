using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LANCommander.Launcher.Custom.Library;

/// <summary>How sure a scan is that a folder holds a game; stronger first.</summary>
public enum InstallScanMatchKind
{
    /// <summary>LapisPacker's <c>.lapispacker/lapis.json</c> names the server's game id.</summary>
    LapisPackerId,

    /// <summary>A <c>.lancommander/{gameId}</c> folder: an install from an earlier launcher or data folder.</summary>
    InstallManifest,

    /// <summary><c>lapis_manifest.json</c>'s Steam AppID is the game's Steam external id.</summary>
    SteamAppId,

    /// <summary>The folder's name, or the manifest's title, reads like the game's title or folder name.</summary>
    Title,
}

/// <summary>A game the server offers, as the scan compares it.</summary>
public sealed record ServerGameRef(Guid Id, string Title, string? DirectoryName = null, string? SteamAppId = null);

/// <summary>What a scan reads from one folder.</summary>
public sealed record InstallFolderInfo(
    string Path,
    string FolderName,
    IReadOnlyList<Guid> LapisPackerGameIds,
    IReadOnlyList<Guid> InstallManifestGameIds,
    uint? AppId,
    string? ManifestTitle);

public sealed record InstallScanMatch(ServerGameRef Game, InstallScanMatchKind Kind)
{
    /// <summary>Ids and AppIDs are taken as they are; a title match waits for the player to tick it.</summary>
    public bool IsStrong => Kind != InstallScanMatchKind.Title;

    public string Reason => Kind switch
    {
        InstallScanMatchKind.LapisPackerId => "LapisPacker game id",
        InstallScanMatchKind.InstallManifest => "earlier install",
        InstallScanMatchKind.SteamAppId => $"Steam AppID {Game.SteamAppId}",
        _ => "title",
    };
}

/// <summary>Matches install folders to the server's games: by id first, then Steam AppID, then title.</summary>
public static class InstallScanMatcher
{
    /// <param name="preferredLapisPackerId">The id <c>lapis.json</c> records for this very server, tried before its others.</param>
    public static InstallScanMatch? Match(InstallFolderInfo folder, IReadOnlyList<ServerGameRef> games, Guid? preferredLapisPackerId = null)
    {
        if (games.Count == 0)
            return null;

        var byId = games.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());

        // Game ids are GUIDs, so one this server has is this game whichever server LapisPacker pushed to
        foreach (var id in Prefer(folder.LapisPackerGameIds, preferredLapisPackerId))
        {
            if (byId.TryGetValue(id, out var game))
                return new InstallScanMatch(game, InstallScanMatchKind.LapisPackerId);
        }

        foreach (var id in folder.InstallManifestGameIds)
        {
            if (byId.TryGetValue(id, out var game))
                return new InstallScanMatch(game, InstallScanMatchKind.InstallManifest);
        }

        if (folder.AppId is { } appId)
        {
            var text = appId.ToString(System.Globalization.CultureInfo.InvariantCulture);

            if (games.FirstOrDefault(g => g.SteamAppId?.Trim() == text) is { } steam)
                return new InstallScanMatch(steam, InstallScanMatchKind.SteamAppId);
        }

        var names = new[] { folder.ManifestTitle, folder.FolderName }.Select(NormalizeTitle).Where(n => n.Length > 0).Distinct().ToList();

        foreach (var name in names)
        {
            var found = games.Where(g => NormalizeTitle(g.Title) == name || NormalizeTitle(g.DirectoryName) == name).ToList();

            // Two games that read the same are a guess either way
            if (found.Count == 1)
                return new InstallScanMatch(found[0], InstallScanMatchKind.Title);
        }

        return null;
    }

    /// <summary>Letters and digits only, lowercased: "DOOM (1993)™" and "doom-1993" read the same.</summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "";

        var builder = new StringBuilder(title.Length);

        foreach (var c in title.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>
    /// One match per game, the strongest (then the first folder) winning, so two copies of a game don't
    /// both get adopted.
    /// </summary>
    public static IReadOnlyList<(InstallFolderInfo Folder, InstallScanMatch Match)> Distinct(IEnumerable<(InstallFolderInfo Folder, InstallScanMatch Match)> matches)
        => matches.GroupBy(m => m.Match.Game.Id)
            .Select(g => g.OrderBy(m => m.Match.Kind).First())
            .OrderBy(m => m.Match.Game.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static IEnumerable<Guid> Prefer(IReadOnlyList<Guid> ids, Guid? preferred)
        => preferred is { } first && ids.Contains(first) ? ids.Where(i => i != first).Prepend(first) : ids;
}
