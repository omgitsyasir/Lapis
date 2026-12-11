using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Models;
using Lapis.SDK.Plugins;
using Lapis.SDK.Plugins.Events;
using Lapis.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.Launcher.Custom.Servers;

/// <summary>
/// The player's servers (<see cref="ServerProfileStore"/>) and which one the SDK talks to. The SDK still reads
/// one server from <c>Settings.yml</c>'s <c>Authentication</c>, so that's kept as a mirror of the active profile:
/// <see cref="ActivateAsync"/> writes it, and <see cref="SyncFromSettings"/> takes whatever upstream's own server
/// selection and sign-in left there (at startup and after each sign-in) as the active profile, with its token.
/// </summary>
public sealed class ServerProfileService(
    ServerProfileStore profiles,
    ISettingsProvider settings,
    IServiceProvider services,
    ILogger<ServerProfileService>? logger = null)
{
    private readonly object _gate = new();
    private readonly List<IDisposable> _subscriptions = new();
    private int _started;

    /// <summary>Raised after the active profile changes; on the changing thread.</summary>
    public event System.Action? ActiveChanged;

    public IReadOnlyList<ServerProfile> Profiles => profiles.List();

    public ServerProfile? Active => profiles.ActiveId is { } id ? profiles.Get(id) : null;

    /// <summary>The server the SDK talks to: the active profile's, else what's in the settings (null for none).</summary>
    public Uri? ActiveAddress
    {
        get
        {
            if (Active is { } active)
                return active.BaseUrl;

            try
            {
                return settings.CurrentValue.Authentication?.ServerAddress;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>The active server's key (see <see cref="ServerProfile.ServerKey"/>); empty for none.</summary>
    public string ActiveServerKey => Lapis.Launcher.Records.ServerCatalogWriter.ServerKey(ActiveAddress);

    /// <summary>
    /// <see cref="ActiveAddress"/> from <paramref name="services"/>, or the settings' server where profiles aren't
    /// registered (fixtures); null for none. Never throws.
    /// </summary>
    public static Uri? ActiveAddressOf(IServiceProvider? services)
    {
        try
        {
            if (services?.GetService<ServerProfileService>() is { } profiles)
                return profiles.ActiveAddress;

            return services?.GetService<ISettingsProvider>()?.CurrentValue.Authentication?.ServerAddress;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Imports the settings' server, then follows sign-ins. Once.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        SafeSync("startup");

        if (services.GetService<IPluginEventBus>() is { } bus)
            _subscriptions.Add(bus.Subscribe<UserLoggedInEvent>((_, _) => { SafeSync("sign-in", connected: true); return Task.CompletedTask; }));
    }

    /// <summary>
    /// Makes the settings' server the active profile (adding one for it if needed) and copies its sign-in into
    /// the profile. Nothing changes when the settings name no server. Returns the active profile.
    /// </summary>
    /// <param name="connected">Record that the player just signed in to it.</param>
    public ServerProfile? SyncFromSettings(bool connected = false)
    {
        lock (_gate)
        {
            var authentication = settings.CurrentValue.Authentication;
            var address = ServerProfiles.Normalize(authentication?.ServerAddress?.ToString());

            if (address == null)
                return Active;

            var existing = profiles.FindByAddress(address);
            // The settings' sign-in is the active server's, signed out included
            var token = Copy(authentication!.Token);

            var desired = (existing ?? new ServerProfile { BaseUrl = address, DisplayName = address.Host }) with
            {
                Token = token,
                LastConnectedOn = connected ? DateTime.UtcNow : existing?.LastConnectedOn,
            };

            var saved = existing == desired ? existing : profiles.Save(desired);

            if (existing == null)
                logger?.LogInformation("[Servers] Added {Server} as a server profile", saved.ServerKey);

            SetActive(saved.Id);

            return saved;
        }
    }

    /// <summary>Adds a server without switching to it.</summary>
    public ServerProfile Add(Uri address, string? displayName = null, IReadOnlyList<ServerProxyHeader>? proxyHeaders = null)
        => profiles.Save(new ServerProfile
        {
            BaseUrl = ServerProfiles.Normalize(address.ToString()) ?? throw new ArgumentException($"'{address}' isn't a server address.", nameof(address)),
            DisplayName = displayName ?? "",
            ProxyHeaders = proxyHeaders ?? [],
        });

    /// <summary>Saves a changed profile (its name, address or headers). The active one's address change reaches the settings.</summary>
    public ServerProfile Update(ServerProfile profile)
    {
        var saved = profiles.Save(profile);

        if (profiles.ActiveId == saved.Id)
            settings.Update(s => s.Authentication.ServerAddress = saved.BaseUrl);

        return saved;
    }

    /// <summary>
    /// Removes a server. Removing the active one signs out of it: the settings name no server and the SDK
    /// disconnects.
    /// </summary>
    public async Task<bool> RemoveAsync(Guid id)
    {
        var wasActive = profiles.ActiveId == id;

        if (!profiles.Remove(id))
            return false;

        if (wasActive)
        {
            await DisconnectAsync();
            SetToken(new AuthToken());
            settings.Update(s => s.Authentication.ServerAddress = null!);
            ActiveChanged?.Invoke();
        }

        return true;
    }

    /// <summary>
    /// Switches the SDK to another server: keeps the current server's sign-in in its profile, disconnects, and
    /// writes the new one's address and sign-in to the settings. Connecting and signing in again is the caller's.
    /// </summary>
    public async Task<ServerProfile> ActivateAsync(Guid id)
    {
        var target = profiles.Get(id) ?? throw new InvalidOperationException("There's no such server.");

        if (profiles.ActiveId == id)
            return target;

        // The settings hold the server being left and its latest sign-in (the SDK refreshes tokens there)
        SafeSync("switch");
        await DisconnectAsync();

        lock (_gate)
        {
            var token = Copy(target.Token) ?? new AuthToken();

            SetToken(token);

            settings.Update(s => s.Authentication.ServerAddress = target.BaseUrl);
            SetActive(id);
        }

        logger?.LogInformation("[Servers] Switched to {Server}", target.ServerKey);

        return target;
    }

    /// <summary>Through the token provider where there is one, since it caches the token it hands out.</summary>
    private void SetToken(AuthToken token)
    {
        if (services.GetService<ITokenProvider>() is { } tokens)
            tokens.SetToken(token);
        else
            settings.Update(s => s.Authentication.Token = token);
    }

    private void SetActive(Guid id)
    {
        if (profiles.ActiveId == id)
            return;

        profiles.ActiveId = id;
        ActiveChanged?.Invoke();
    }

    private void SafeSync(string reason, bool connected = false)
    {
        try
        {
            SyncFromSettings(connected);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[Servers] Couldn't record the settings' server as a profile ({Reason})", reason);
        }
    }

    private async Task DisconnectAsync()
    {
        try
        {
            if (services.GetService<IConnectionClient>() is { } connection && connection.IsConnected())
                await connection.DisconnectAsync();
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "[Servers] Disconnecting from the old server failed");
        }
    }

    private static AuthToken? Copy(AuthToken? token)
        => ServerProfiles.IsEmpty(token) ? null : new AuthToken { AccessToken = token!.AccessToken, RefreshToken = token.RefreshToken, Expiration = token.Expiration };
}
