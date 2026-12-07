using System;
using System.Threading.Tasks;
using LANCommander.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LANCommander.Launcher.Custom;

/// <summary>
/// The signed-in user's id, for keying Lapis data per user. Read from the server's profile when online
/// and remembered per server in <see cref="LapisStore"/>, so achievements earned offline still queue
/// under the right user.
/// </summary>
public sealed class LapisUserContext(
    IServiceProvider services,
    LapisStore store,
    LapisCapabilityService capabilities,
    LapisApiClient api,
    ILogger<LapisUserContext> logger)
{
    private Guid? _userId;
    private string? _serverKey;

    /// <summary>The last known user for the configured server, without asking it.</summary>
    public Guid? CachedUserId
    {
        get
        {
            var serverKey = capabilities.ServerKey;

            if (_serverKey != serverKey)
            {
                _serverKey = serverKey;
                _userId = Guid.TryParse(store.Get(Key(serverKey)), out var cached) ? cached : null;
            }

            return _userId;
        }
    }

    /// <summary>The user, asking the server when online.</summary>
    public async Task<Guid?> GetUserIdAsync(bool refresh = false)
    {
        if (!refresh && CachedUserId is { } known)
            return known;

        if (api.IsOnline && services.GetService<ProfileClient>() is { } profiles)
        {
            try
            {
                var profile = await profiles.GetAsync(forceLoad: refresh);

                if (profile != null && profile.Id != Guid.Empty)
                {
                    Remember(profile.Id);
                    return profile.Id;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read the signed-in user's profile");
            }
        }

        return CachedUserId;
    }

    /// <summary>Records who signed in, from the login event.</summary>
    public void Remember(Guid userId)
    {
        var serverKey = capabilities.ServerKey;

        _serverKey = serverKey;
        _userId = userId;
        store.Set(Key(serverKey), userId.ToString());
    }

    public void Forget()
    {
        var serverKey = capabilities.ServerKey;

        _serverKey = serverKey;
        _userId = null;
        store.Set(Key(serverKey), null);
    }

    private static string Key(string serverKey) => $"user:{serverKey}";
}
