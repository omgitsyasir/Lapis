using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom.Identity;

/// <summary>
/// Settings → Player Identity: the name and SteamID64 games are told to use, through
/// <c>LAPIS_PLAYER_NAME</c> and <c>LAPIS_STEAM_ID</c>. Kept in <see cref="LapisStore"/> (<c>lapis.db</c>), the
/// same for every server. An empty persona name means the signed-in user's name; an empty SteamID64 means
/// <see cref="DefaultSteamId"/>, the ID Goldberg uses out of the box, so saves made under it keep working.
/// </summary>
public sealed class LapisPlayerIdentity(IServiceProvider services, LapisStore store, ILogger<LapisPlayerIdentity>? logger = null)
{
    /// <summary>Goldberg's default SteamID64.</summary>
    public const string DefaultSteamId = "76561197960287930";

    /// <summary>A SteamID64 is 17 digits.</summary>
    public const int SteamIdLength = 17;

    public const string PlayerNameVariable = "LAPIS_PLAYER_NAME";
    public const string SteamIdVariable = "LAPIS_STEAM_ID";
    public const string SuppressOverlayVariable = "LAPIS_SUPPRESS_EMULATOR_OVERLAY";

    /// <summary>The name used when neither a persona name nor a signed-in user is known.</summary>
    public const string FallbackName = "Player";

    private const string StoreKey = "player-identity";
    private const string LastUserNameKey = "player-identity:last-user-name";
    private static readonly TimeSpan ProfileTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Raised after <see cref="Save"/>.</summary>
    public event Action? Changed;

    /// <summary>The saved values, empty for "use the default".</summary>
    public (string PersonaName, string SteamId) GetSaved()
    {
        try
        {
            if (store.Get(StoreKey) is { } json && JsonSerializer.Deserialize<Saved>(json) is { } saved)
                return (saved.PersonaName?.Trim() ?? "", saved.SteamId?.Trim() ?? "");
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Ignoring an unreadable player identity");
        }

        return ("", "");
    }

    /// <summary>
    /// Saves the persona name and SteamID64; empty or default values are stored as empty, so they keep
    /// following the signed-in user and Goldberg's default. Throws <see cref="ArgumentException"/> for a
    /// SteamID64 that <see cref="ValidateSteamId"/> refuses.
    /// </summary>
    public void Save(string? personaName, string? steamId)
    {
        steamId = steamId?.Trim() ?? "";

        if (steamId.Length > 0 && ValidateSteamId(steamId) is { } error)
            throw new ArgumentException(error, nameof(steamId));

        if (steamId == DefaultSteamId)
            steamId = "";

        store.Set(StoreKey, JsonSerializer.Serialize(new Saved(personaName?.Trim() ?? "", steamId)));
        Changed?.Invoke();
    }

    /// <summary>Null when <paramref name="steamId"/> is a 17-digit unsigned 64-bit integer, else why not.</summary>
    public static string? ValidateSteamId(string? steamId)
    {
        var value = steamId?.Trim() ?? "";

        if (value.Length != SteamIdLength)
            return $"A SteamID64 is {SteamIdLength} digits.";

        foreach (var c in value)
        {
            if (c is < '0' or > '9')
                return "A SteamID64 has only digits.";
        }

        return ulong.TryParse(value, out _) ? null : "That isn't a 64-bit number.";
    }

    /// <summary>The SteamID64 games get: the saved one when valid, else <see cref="DefaultSteamId"/>.</summary>
    public string GetSteamId()
    {
        var saved = GetSaved().SteamId;

        return saved.Length > 0 && ValidateSteamId(saved) == null ? saved : DefaultSteamId;
    }

    /// <summary>The name games get: the saved persona name, else the signed-in user's name.</summary>
    public async Task<string> GetPersonaNameAsync(CancellationToken cancellationToken = default)
    {
        var saved = GetSaved().PersonaName;

        if (saved.Length > 0)
            return saved;

        return await GetUserNameAsync(cancellationToken) ?? FallbackName;
    }

    /// <summary>
    /// The signed-in user's name (the server's user name, not the alias), asking the server for at most
    /// <see cref="ProfileTimeout"/>, else the last one seen; null when never known.
    /// </summary>
    public async Task<string?> GetUserNameAsync(CancellationToken cancellationToken = default)
    {
        if (services.GetService<ProfileClient>() is { } profiles && services.GetService<LapisApiClient>() is { IsOnline: true })
        {
            try
            {
                var profile = await profiles.GetAsync().WaitAsync(ProfileTimeout, cancellationToken);

                if (!string.IsNullOrWhiteSpace(profile?.UserName))
                {
                    store.Set(LastUserNameKey, profile.UserName.Trim());
                    return profile.UserName.Trim();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger?.LogDebug(ex, "Could not read the signed-in user's name");
            }
        }

        return store.Get(LastUserNameKey) is { Length: > 0 } last ? last : null;
    }

    /// <summary>The identity variables every launched game gets.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetEnvironmentAsync(CancellationToken cancellationToken = default)
        => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlayerNameVariable] = await GetPersonaNameAsync(cancellationToken),
            [SteamIdVariable] = GetSteamId(),
            [SuppressOverlayVariable] = "1",
        };

    private sealed record Saved(string? PersonaName, string? SteamId);
}
