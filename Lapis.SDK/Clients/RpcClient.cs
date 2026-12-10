using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Lapis.SDK.Models;
using Lapis.SDK.Rpc.Client;
using Lapis.SDK.Rpc.Server;

namespace Lapis.SDK.Services;

// Base Client
public class RpcClient(IRpcSubscriber subscriber)
{
    internal static IRpcHub Hub { get; set; }
    
    IRpcSubscriber _subscriber = subscriber;

    public bool IsConnected => _subscriber.IsConnectedAsync().Result;

    public async Task ConnectAsync(Uri address)
        => await _subscriber.ConnectAsync(address);
    
    public async Task<bool> DisconnectAsync()
        => await _subscriber.DisconnectAsync();
}