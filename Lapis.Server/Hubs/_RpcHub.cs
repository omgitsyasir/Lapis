using Lapis.SDK.Rpc.Client;
using Lapis.SDK.Rpc.Server;
using Lapis.SDK.Services;
using Lapis.Server.Services;
using Lapis.Server.Services.PowerShell;
using Microsoft.AspNetCore.SignalR;
using ZiggyCreatures.Caching.Fusion;

namespace Lapis.Server.Hubs;

public partial class RpcHub(
    IFusionCache cache,
    ILogger<RpcHub> logger,
    ServerService serverService,
    GameService gameService,
    ScriptDebugger scriptDebugger,
    ScriptClient scriptClient,
    PlaySessionKeepAliveTracker keepAliveTracker,
    PresenceService presenceService,
    IServiceScopeFactory scopeFactory,
    Lapis.Server.Services.MatchStatistics.MatchNotificationDispatcher matchNotificationDispatcher) : Hub<IRpcSubscriber>, IRpcHub
{
    private string GetConnectionsCacheKey(string userIdentifier) => $"RPC/Connections/{userIdentifier}";
    
    public override async Task OnConnectedAsync()
    {
        var cacheKey = GetConnectionsCacheKey(Context.UserIdentifier);
        
        var connections = await cache.TryGetAsync<List<string>>(cacheKey);
        
        connections = connections.HasValue
            ? new List<string>(connections.Value)
            : new List<string>();
        
        connections.Value.RemoveAll(c => c == Context.ConnectionId);
        connections.Value.Add(Context.ConnectionId);
        
        await cache.SetAsync(cacheKey, connections.Value);
        
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var cacheKey = GetConnectionsCacheKey(Context.UserIdentifier);
        
        var connections = await cache.TryGetAsync<List<string>>(cacheKey);

        if (connections.HasValue)
        {
            connections.Value.RemoveAll(c => c == Context.ConnectionId);
            
            await cache.SetAsync(cacheKey, connections.Value);
        }
    }
}