using System.Threading.Tasks;

namespace Lapis.SDK.Rpc.Client;

public partial interface IRpcSubscriber
{
    public Task<bool> IsConnectedAsync();
}