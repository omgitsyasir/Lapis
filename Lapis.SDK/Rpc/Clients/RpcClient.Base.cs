using System;
using System.Threading.Tasks;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Extensions;
using Lapis.SDK.Rpc.Client;
using Lapis.SDK.Rpc.Server;
using Lapis.SDK.Services;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace Lapis.SDK.Rpc.Clients;

internal partial class RpcSubscriber(
    ITokenProvider tokenProvider,
    PresenceClient presence,
    ILogger<RpcSubscriber> logger,
    IServerRequestHeaders requestHeaders = null) : IRpcSubscriber
{
    private HubConnection _connection = default!;
    
    public async Task<bool> ConnectAsync(Uri serverAddress)
    {
        try
        {
            var hubUri = serverAddress.Join("rpc");

            _connection = new HubConnectionBuilder()
                .WithUrl(hubUri, options =>
                {
                    options.AccessTokenProvider = () => Task.FromResult(tokenProvider.GetToken().AccessToken);
                    requestHeaders?.ApplyTo(hubUri, options.Headers);
                })
                .Build();

            RpcClient.Hub = _connection.ServerProxy<IRpcHub>();

            _ = _connection.ClientRegistration<IRpcSubscriber>(this);

            _connection.Closed += _ =>
            {
                presence.OnDisconnected();
                return Task.CompletedTask;
            };

            await _connection.StartAsync();

            presence.OnConnected();

            return true;
        }
        catch(Exception ex) 
        {
            logger.LogError(ex, "Failed to connect to RPC server at {ServerAddress}", serverAddress);
            return false;
        }
    }

    public async Task<bool> DisconnectAsync()
    {
        try
        {
            if (_connection != null)
            {
                await _connection.StopAsync();
                await _connection.DisposeAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to disconnect from RPC server");
            return false;
        }
    }
}