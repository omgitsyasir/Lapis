using System;
using System.Threading.Tasks;

namespace Lapis.SDK.Rpc.Server;

public partial interface IRpcHub
{
    Task GameKeepAliveAsync(Guid gameId);
}
