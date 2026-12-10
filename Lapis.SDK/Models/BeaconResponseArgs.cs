using System.Net;

namespace Lapis.SDK.Models;

public class BeaconResponseArgs
{
    public IPEndPoint EndPoint { get; set; }
    public BeaconMessage Message { get; set; }
}