using System;
using System.Threading.Tasks;
using Lapis.SDK.Models;
using Lapis.SDK.Rpc.Client;

namespace Lapis.SDK.Rpc.Clients;

internal partial class RpcSubscriber : IRpcSubscriber
{
    public Task PresenceChangedAsync(UserPresence userPresence)
    {
        presence.OnPresenceChanged(userPresence);
        return Task.CompletedTask;
    }

    public Task PresenceEndedAsync(Guid userId)
    {
        presence.OnPresenceEnded(userId);
        return Task.CompletedTask;
    }
}
