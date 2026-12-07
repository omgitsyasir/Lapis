using System.Text.Json;
using System.Text.RegularExpressions;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom.Bridges;

/// <summary>
/// Stores and serves Bridge Profiles: the server's default (no game) and per-game overrides. A
/// game's profile is merged over the default when it's delivered, so the default carries what
/// every game shares (e.g. the transport) and a game only states what differs.
/// </summary>
public sealed partial class BridgeProfileService(LapisDatabase database)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The default profile, or the built-in default if none has been saved.</summary>
    public async Task<BridgeProfileDocument> GetDefaultAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var stored = await context.BridgeProfiles.AsNoTracking()
            .Where(p => p.GameId == null)
            .OrderBy(p => p.CreatedOn)
            .FirstOrDefaultAsync(cancellationToken);

        return stored != null ? ToDocument(stored) : BuiltInDefault();
    }

    /// <summary>A game's own profile, unmerged, or null if it has none.</summary>
    public async Task<BridgeProfileDocument?> GetForGameAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var stored = await context.BridgeProfiles.AsNoTracking()
            .FirstOrDefaultAsync(p => p.GameId == gameId, cancellationToken);

        return stored != null ? ToDocument(stored) : null;
    }

    /// <summary>What the launcher gets for a game: its profile merged over the default.</summary>
    public async Task<BridgeProfileDocument> GetEffectiveAsync(Guid? gameId, CancellationToken cancellationToken = default)
    {
        var defaults = await GetDefaultAsync(cancellationToken);

        if (gameId == null)
            return defaults;

        var game = await GetForGameAsync(gameId.Value, cancellationToken);

        return Merge(defaults, game, gameId.Value);
    }

    /// <summary>Saves a profile (the default when <see cref="BridgeProfileDocument.GameId"/> is null).</summary>
    /// <exception cref="BridgeProfileValidationException">The profile is invalid.</exception>
    public async Task SaveAsync(BridgeProfileDocument document, CancellationToken cancellationToken = default)
    {
        var errors = Validate(document);

        if (errors.Count > 0)
            throw new BridgeProfileValidationException(errors);

        await using var context = await database.CreateAsync(cancellationToken);

        var stored = await context.BridgeProfiles.FirstOrDefaultAsync(p => p.GameId == document.GameId, cancellationToken);
        var now = DateTime.UtcNow;

        if (stored == null)
        {
            stored = new BridgeProfile { Id = Guid.NewGuid(), GameId = document.GameId, CreatedOn = now };
            context.BridgeProfiles.Add(stored);
        }

        stored.SchemaVersion = BridgeProfileDocument.CurrentSchemaVersion;
        stored.Transport = document.Transport;
        stored.EndpointName = string.IsNullOrWhiteSpace(document.EndpointName) ? null : document.EndpointName.Trim();
        stored.FieldMappingsJson = JsonSerializer.Serialize(Clean(document.FieldMappings), Json);
        stored.EnvironmentVariablesJson = JsonSerializer.Serialize(Clean(document.EnvironmentVariables), Json);
        stored.BridgesJson = JsonSerializer.Serialize(document.Bridges.Where(b => !string.IsNullOrWhiteSpace(b.Bridge)).ToList(), Json);
        stored.UpdatedOn = now;

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Removes a game's own profile, so it gets the default again. False if it had none.</summary>
    public async Task<bool> DeleteForGameAsync(Guid gameId, CancellationToken cancellationToken = default)
    {
        await using var context = await database.CreateAsync(cancellationToken);

        var stored = await context.BridgeProfiles.Where(p => p.GameId == gameId).ToListAsync(cancellationToken);

        if (stored.Count == 0)
            return false;

        context.BridgeProfiles.RemoveRange(stored);
        await context.SaveChangesAsync(cancellationToken);

        return true;
    }

    /// <summary>Why <paramref name="document"/> can't be saved; empty when it can.</summary>
    public static IReadOnlyList<string> Validate(BridgeProfileDocument document)
    {
        var errors = new List<string>();

        if (document.SchemaVersion > BridgeProfileDocument.CurrentSchemaVersion)
            errors.Add($"Schema version {document.SchemaVersion} is newer than this server supports ({BridgeProfileDocument.CurrentSchemaVersion}).");

        if (!Enum.IsDefined(document.Transport))
            errors.Add($"Unknown transport {document.Transport}.");

        if (document.EndpointName is { Length: > 512 })
            errors.Add("The endpoint name is longer than 512 characters.");

        if (document.Transport == BridgeTransportMode.LocalHttp && !string.IsNullOrWhiteSpace(document.EndpointName)
            && !int.TryParse(document.EndpointName, out _)
            && !(Uri.TryCreate(document.EndpointName, UriKind.Absolute, out var uri) && uri.IsLoopback))
            errors.Add("A LocalHttp endpoint must be a port or a loopback URL, e.g. http://127.0.0.1:27060/.");

        foreach (var name in document.EnvironmentVariables.Keys.Where(k => !EnvironmentVariableName().IsMatch(k)))
            errors.Add($"'{name}' isn't a valid environment variable name.");

        foreach (var field in document.FieldMappings.Keys.Where(string.IsNullOrWhiteSpace))
            errors.Add("A field mapping has no Lapis field.");

        foreach (var entry in document.Bridges.Where(b => !string.IsNullOrWhiteSpace(b.Bridge) && !BridgeKey().IsMatch(b.Bridge)))
            errors.Add($"'{entry.Bridge}' isn't a valid bridge key (lowercase words separated by '.' or '-', e.g. presence.log-tail).");

        return errors;
    }

    /// <summary>The default every server starts with: a named pipe per game and user.</summary>
    public static BridgeProfileDocument BuiltInDefault() => new()
    {
        Transport = BridgeTransportMode.NamedPipe,
        EndpointName = "lapis-bridge-{gameId}",
        EnvironmentVariables = new(StringComparer.Ordinal)
        {
            ["LAPIS_BRIDGE_ENDPOINT"] = "lapis-bridge-{gameId}",
            ["LAPIS_GAME_ID"] = "{gameId}",
        },
    };

    /// <summary><paramref name="game"/> over <paramref name="defaults"/>: scalars replace, maps merge by key, bridges merge by key.</summary>
    public static BridgeProfileDocument Merge(BridgeProfileDocument defaults, BridgeProfileDocument? game, Guid gameId)
    {
        if (game == null)
        {
            var copy = Clone(defaults);
            copy.GameId = gameId;
            return copy;
        }

        var merged = Clone(defaults);

        merged.GameId = gameId;
        merged.Transport = game.Transport;
        merged.EndpointName = game.EndpointName ?? defaults.EndpointName;
        merged.UpdatedOn = game.UpdatedOn > defaults.UpdatedOn ? game.UpdatedOn : defaults.UpdatedOn;

        foreach (var (key, value) in game.FieldMappings)
            merged.FieldMappings[key] = value;

        foreach (var (key, value) in game.EnvironmentVariables)
            merged.EnvironmentVariables[key] = value;

        foreach (var entry in game.Bridges)
        {
            merged.Bridges.RemoveAll(b => string.Equals(b.Bridge, entry.Bridge, StringComparison.Ordinal));
            merged.Bridges.Add(entry);
        }

        return merged;
    }

    static BridgeProfileDocument ToDocument(BridgeProfile stored) => new()
    {
        SchemaVersion = stored.SchemaVersion,
        GameId = stored.GameId,
        UpdatedOn = stored.UpdatedOn,
        Transport = stored.Transport,
        EndpointName = stored.EndpointName,
        FieldMappings = ReadMap(stored.FieldMappingsJson),
        EnvironmentVariables = ReadMap(stored.EnvironmentVariablesJson),
        Bridges = JsonSerializer.Deserialize<List<BridgeProfileEntry>>(stored.BridgesJson, Json) ?? [],
    };

    static BridgeProfileDocument Clone(BridgeProfileDocument document) =>
        JsonSerializer.Deserialize<BridgeProfileDocument>(JsonSerializer.Serialize(document, Json), Json)!
            .WithOrdinalMaps();

    static Dictionary<string, string> ReadMap(string json) =>
        new(JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json) ?? [], StringComparer.Ordinal);

    static Dictionary<string, string> Clean(Dictionary<string, string> map) =>
        map.Where(p => !string.IsNullOrWhiteSpace(p.Key))
            .ToDictionary(p => p.Key.Trim(), p => p.Value ?? "", StringComparer.Ordinal);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvironmentVariableName();

    [GeneratedRegex("^[a-z0-9]+([.-][a-z0-9]+)*$")]
    private static partial Regex BridgeKey();
}

file static class BridgeProfileDocumentExtensions
{
    public static BridgeProfileDocument WithOrdinalMaps(this BridgeProfileDocument document)
    {
        document.FieldMappings = new(document.FieldMappings, StringComparer.Ordinal);
        document.EnvironmentVariables = new(document.EnvironmentVariables, StringComparer.Ordinal);
        return document;
    }
}

public sealed class BridgeProfileValidationException(IReadOnlyList<string> errors)
    : Exception(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
