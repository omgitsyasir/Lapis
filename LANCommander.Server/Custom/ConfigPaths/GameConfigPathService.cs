using LANCommander.Custom.Contracts.ConfigPaths;
using LANCommander.SDK.Enums;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.ConfigPaths;

/// <summary>
/// A game's config paths (<c>Lapis_GameConfigPaths</c>): edited on the game's Config paths page, pushed by
/// LapisPacker, read by the launcher's Info tab. Metadata only; nothing syncs them.
/// </summary>
public sealed class GameConfigPathService(LapisDatabase database)
{
    public const int MaxPaths = 200;

    public async Task<List<GameConfigPath>> GetAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        return await context.GameConfigPaths.AsNoTracking()
            .Where(p => p.GameId == gameId)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Path)
            .ToListAsync(cancellationToken);
    }

    public async Task<GameConfigPathsResponse> GetResponseAsync(Guid gameId, CancellationToken cancellationToken = default) => new()
    {
        GameId = gameId,
        ConfigPaths = (await GetAsync(gameId, cancellationToken)).Select(ToInfo).ToList(),
    };

    /// <summary>
    /// Replaces the game's whole list with <paramref name="paths"/>, as the editor saves it: rows are kept
    /// by id, missing ones removed, new ones added.
    /// </summary>
    public async Task SaveAllAsync(Guid gameId, IReadOnlyList<GameConfigPath> paths, CancellationToken cancellationToken = default)
    {
        var errors = Validate(paths.Select(ToInfo)).ToList();

        if (errors.Count > 0)
            throw new GameConfigPathValidationException(errors);

        await using var context = await database.CreateAsync(cancellationToken);
        var existing = await context.GameConfigPaths.Where(p => p.GameId == gameId).ToDictionaryAsync(p => p.Id, cancellationToken);
        var now = DateTime.UtcNow;
        var order = 0;

        foreach (var path in paths)
        {
            if (path.Id != Guid.Empty && existing.Remove(path.Id, out var row))
            {
                Copy(path, row);
            }
            else
            {
                row = new GameConfigPath { Id = Guid.NewGuid(), GameId = gameId, CreatedOn = now, Source = string.IsNullOrWhiteSpace(path.Source) ? GameConfigPathSources.Manual : path.Source };
                Copy(path, row);
                context.GameConfigPaths.Add(row);
            }

            row.SortOrder = order++;
            row.UpdatedOn = now;
        }

        context.GameConfigPaths.RemoveRange(existing.Values);
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Stores one source's paths (the API's PUT): matched to that source's rows by type and path, ignoring
    /// case; with <see cref="GameConfigPathsRequest.ReplaceSource"/> the source's unlisted rows go. Other
    /// sources' rows are never touched.
    /// </summary>
    public async Task<GameConfigPathsResponse> PutAsync(Guid gameId, GameConfigPathsRequest request, CancellationToken cancellationToken = default)
    {
        var errors = Validate(request.ConfigPaths).ToList();

        if (errors.Count > 0)
            throw new GameConfigPathValidationException(errors);

        var source = string.IsNullOrWhiteSpace(request.Source) ? GameConfigPathSources.Manual : request.Source.Trim();

        if (source.Length > 64)
            throw new GameConfigPathValidationException(["The source name is longer than 64 characters."]);

        await using var context = await database.CreateAsync(cancellationToken);
        var all = await context.GameConfigPaths.Where(p => p.GameId == gameId).ToListAsync(cancellationToken);
        var mine = all.Where(p => string.Equals(p.Source, source, StringComparison.OrdinalIgnoreCase))
            .GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        var now = DateTime.UtcNow;
        var order = all.Count == 0 ? 0 : all.Max(p => p.SortOrder) + 1;
        var kept = new HashSet<Guid>();

        foreach (var info in request.ConfigPaths)
        {
            var incoming = FromInfo(info, gameId, source);

            if (mine.TryGetValue(Key(incoming), out var row))
            {
                Copy(incoming, row);
            }
            else
            {
                row = incoming;
                row.Id = Guid.NewGuid();
                row.CreatedOn = now;
                row.SortOrder = order++;
                context.GameConfigPaths.Add(row);
                mine[Key(row)] = row;
            }

            row.UpdatedOn = now;
            kept.Add(row.Id);
        }

        if (request.ReplaceSource)
            context.GameConfigPaths.RemoveRange(mine.Values.Where(p => !kept.Contains(p.Id)));

        await context.SaveChangesAsync(cancellationToken);

        return await GetResponseAsync(gameId, cancellationToken);
    }

    static string Key(GameConfigPath path) => $"{path.Type}|{path.Path.Replace('\\', '/').Trim().ToLowerInvariant()}";

    static void Copy(GameConfigPath from, GameConfigPath to)
    {
        to.Type = from.Type;
        to.Path = from.Path.Trim();
        to.WorkingDirectory = string.IsNullOrWhiteSpace(from.WorkingDirectory) ? null : from.WorkingDirectory.Trim();
        to.IsRegex = from.IsRegex;
        to.Platforms = from.Platforms;
        to.Description = string.IsNullOrWhiteSpace(from.Description) ? null : from.Description.Trim();
    }

    public static IEnumerable<string> Validate(IEnumerable<GameConfigPathInfo> paths)
    {
        var count = 0;

        foreach (var path in paths)
        {
            count++;

            if (string.IsNullOrWhiteSpace(path.Path))
                yield return $"Path {count} is empty.";
            else if (path.Path.Length > 1024)
                yield return $"Path {count} is longer than 1024 characters.";

            if (path.WorkingDirectory?.Length > 1024)
                yield return $"The working directory of path {count} is longer than 1024 characters.";

            if (path.Description?.Length > 512)
                yield return $"The description of path {count} is longer than 512 characters.";

            if (!Enum.TryParse<SavePathType>(path.Type, true, out _))
                yield return $"Path {count} has an unknown type \"{path.Type}\" (File or Registry).";

            if (!string.IsNullOrWhiteSpace(path.Platforms) && !Enum.TryParse<RuntimePlatform>(path.Platforms, true, out _))
                yield return $"Path {count} has unknown platforms \"{path.Platforms}\".";
        }

        if (count > MaxPaths)
            yield return $"A game can have at most {MaxPaths} config paths.";
    }

    public static GameConfigPathInfo ToInfo(GameConfigPath path) => new()
    {
        Id = path.Id,
        Type = path.Type.ToString(),
        Path = path.Path,
        WorkingDirectory = path.WorkingDirectory,
        IsRegex = path.IsRegex,
        Platforms = path.Platforms == RuntimePlatform.None ? null : path.Platforms.ToString(),
        Description = path.Description,
        Source = path.Source,
        SortOrder = path.SortOrder,
    };

    static GameConfigPath FromInfo(GameConfigPathInfo info, Guid gameId, string source) => new()
    {
        Id = info.Id,
        GameId = gameId,
        Type = Enum.TryParse<SavePathType>(info.Type, true, out var type) ? type : SavePathType.File,
        Path = info.Path.Trim(),
        WorkingDirectory = string.IsNullOrWhiteSpace(info.WorkingDirectory) ? null : info.WorkingDirectory.Trim(),
        IsRegex = info.IsRegex,
        Platforms = !string.IsNullOrWhiteSpace(info.Platforms) && Enum.TryParse<RuntimePlatform>(info.Platforms, true, out var platforms) ? platforms : RuntimePlatform.None,
        Description = string.IsNullOrWhiteSpace(info.Description) ? null : info.Description.Trim(),
        Source = source,
    };
}

public sealed class GameConfigPathValidationException(IReadOnlyList<string> errors)
    : Exception(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
