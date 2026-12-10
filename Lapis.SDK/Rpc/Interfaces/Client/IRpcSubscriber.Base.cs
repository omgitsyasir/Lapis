using System;
using System.Threading.Tasks;
using Lapis.SDK.Rpc.Server;

namespace Lapis.SDK.Rpc.Client;

public partial interface IRpcSubscriber
{
    internal Task<bool> ConnectAsync(Uri serverAddress);
    internal Task<bool> DisconnectAsync();
}