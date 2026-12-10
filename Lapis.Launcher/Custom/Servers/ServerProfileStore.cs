using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Lapis.SDK.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>
/// The servers the player has added, in <c>lapis.db</c>'s <c>Lapis_ServerProfiles</c> (one per server key), and
/// which one is active (<c>servers:active</c> in <c>Lapis_KeyValues</c>). Tokens and secret header values are
/// stored through <see cref="SecretProtector"/>. Profiles are cached in memory, since
/// <see cref="ServerProxyHeaders"/> reads them on every request.
/// </summary>
public sealed class ServerProfileStore(LapisStore store, SecretProtector protector, ILogger<ServerProfileStore>? logger = null)
{
    private const string ActiveKey = "servers:active";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private List<ServerProfile>? _cache;

    /// <summary>Raised after any profile, or the active one, changes; on the writing thread.</summary>
    public event System.Action? Changed;

    /// <summary>Every profile, by display name.</summary>
    public IReadOnlyList<ServerProfile> List()
    {
        lock (_gate)
            return _cache ??= Load();
    }

    public ServerProfile? Get(Guid id) => List().FirstOrDefault(p => p.Id == id);

    /// <summary>The profile for the server <paramref name="address"/> goes to, by scheme, host and port.</summary>
    public ServerProfile? FindByAddress(Uri? address) => address == null ? null : List().FirstOrDefault(p => p.Serves(address));

    public Guid? ActiveId
    {
        get => Guid.TryParse(store.Get(ActiveKey), out var id) && Get(id) != null ? id : null;
        set
        {
            if (value == ActiveId)
                return;

            store.Set(ActiveKey, value?.ToString("D"));
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Adds or replaces a profile (by <see cref="ServerProfile.Id"/>; a new one gets an id and its creation time).
    /// Throws <see cref="ArgumentException"/> for a header that can't be sent, and
    /// <see cref="InvalidOperationException"/> when another profile already has this server.
    /// </summary>
    public ServerProfile Save(ServerProfile profile)
    {
        if (profile.ProxyHeaders.Select(h => h.Problem()).FirstOrDefault(p => p != null) is { } problem)
            throw new ArgumentException(problem, nameof(profile));

        if (profile.ProxyHeaders.GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
            throw new ArgumentException($"'{duplicate.Key}' is listed twice.", nameof(profile));

        var saved = profile with
        {
            Id = profile.Id == Guid.Empty ? Guid.NewGuid() : profile.Id,
            DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.BaseUrl.Host : profile.DisplayName.Trim(),
            CreatedOn = profile.CreatedOn == default ? DateTime.UtcNow : profile.CreatedOn.ToUniversalTime(),
        };

        if (List().FirstOrDefault(p => p.Id != saved.Id && p.ServerKey == saved.ServerKey) is { } other)
            throw new InvalidOperationException($"{other.DisplayName} is already this server.");

        lock (_gate)
        {
            using var connection = store.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Lapis_ServerProfiles (Id, ServerKey, DisplayName, BaseUrl, UserName, Token, ProxyHeaders, CreatedOn, LastConnectedOn)
                VALUES ($id, $key, $name, $url, $user, $token, $headers, $created, $connected)
                ON CONFLICT(Id) DO UPDATE SET
                    ServerKey = excluded.ServerKey, DisplayName = excluded.DisplayName, BaseUrl = excluded.BaseUrl,
                    UserName = excluded.UserName, Token = excluded.Token, ProxyHeaders = excluded.ProxyHeaders,
                    LastConnectedOn = excluded.LastConnectedOn
                """;
            command.Parameters.AddWithValue("$id", saved.Id.ToString("D"));
            command.Parameters.AddWithValue("$key", saved.ServerKey);
            command.Parameters.AddWithValue("$name", saved.DisplayName);
            command.Parameters.AddWithValue("$url", saved.BaseUrl.ToString());
            command.Parameters.AddWithValue("$user", (object?)saved.UserName ?? DBNull.Value);
            command.Parameters.AddWithValue("$token", (object?)ProtectToken(saved.Token) ?? DBNull.Value);
            command.Parameters.AddWithValue("$headers", saved.ProxyHeaders.Count == 0 ? DBNull.Value : ProtectHeaders(saved.ProxyHeaders));
            command.Parameters.AddWithValue("$created", saved.CreatedOn.ToString("O"));
            command.Parameters.AddWithValue("$connected", (object?)saved.LastConnectedOn?.ToUniversalTime().ToString("O") ?? DBNull.Value);
            command.ExecuteNonQuery();

            _cache = null;
        }

        Changed?.Invoke();

        return Get(saved.Id)!;
    }

    /// <summary>Removes a profile (and stops it being the active one). False when there's none.</summary>
    public bool Remove(Guid id)
    {
        int removed;

        lock (_gate)
        {
            using var connection = store.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Lapis_ServerProfiles WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            removed = command.ExecuteNonQuery();

            _cache = null;
        }

        if (removed == 0)
            return false;

        if (Guid.TryParse(store.Get(ActiveKey), out var active) && active == id)
            store.Set(ActiveKey, null);

        Changed?.Invoke();
        return true;
    }

    private List<ServerProfile> Load()
    {
        var result = new List<ServerProfile>();

        using var connection = store.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, DisplayName, BaseUrl, UserName, Token, ProxyHeaders, CreatedOn, LastConnectedOn FROM Lapis_ServerProfiles";

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            try
            {
                result.Add(new ServerProfile
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    DisplayName = reader.GetString(1),
                    BaseUrl = new Uri(reader.GetString(2)),
                    UserName = Nullable(reader, 3),
                    Token = UnprotectToken(Nullable(reader, 4)),
                    ProxyHeaders = UnprotectHeaders(Nullable(reader, 5)),
                    CreatedOn = Time(reader.GetString(6)),
                    LastConnectedOn = Nullable(reader, 7) is { } connected ? Time(connected) : null,
                });
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "[Servers] Skipped a server profile that couldn't be read");
            }
        }

        return result.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.ServerKey, StringComparer.Ordinal).ToList();
    }

    private string? ProtectToken(AuthToken? token)
        => ServerProfiles.IsEmpty(token) ? null : protector.Protect(JsonSerializer.Serialize(token, Json));

    private AuthToken? UnprotectToken(string? stored)
        => protector.Unprotect(stored) is { } json ? JsonSerializer.Deserialize<AuthToken>(json, Json) : null;

    private string ProtectHeaders(IReadOnlyList<ServerProxyHeader> headers)
        => JsonSerializer.Serialize(headers.Select(h => new StoredHeader(h.Name, h.IsSecret ? protector.Protect(h.Value)! : h.Value, h.IsSecret)), Json);

    /// <summary>A secret header that can't be read back (another machine, a lost key) is dropped, to be entered again.</summary>
    private IReadOnlyList<ServerProxyHeader> UnprotectHeaders(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return [];

        var result = new List<ServerProxyHeader>();

        foreach (var header in JsonSerializer.Deserialize<List<StoredHeader>>(stored, Json) ?? [])
        {
            var value = header.Secret ? protector.Unprotect(header.Value) : header.Value;

            if (value != null)
                result.Add(new ServerProxyHeader(header.Name, value, header.Secret));
        }

        return result;
    }

    private static string? Nullable(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static DateTime Time(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    private sealed record StoredHeader(string Name, string Value, bool Secret);
}
