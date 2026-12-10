using System.Net;
using System.Threading.Tasks;
using Lapis.SDK.Models;

namespace Lapis.SDK.Interceptors;

public interface IBeaconMessageInterceptor
{
    Task<BeaconMessage> ExecuteAsync(BeaconMessage message, IPEndPoint interfaceEndPoint);
}