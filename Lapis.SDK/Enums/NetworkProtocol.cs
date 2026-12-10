using System.ComponentModel.DataAnnotations;

namespace Lapis.SDK.Enums
{
    public enum NetworkProtocol
    {
        [Display(Name = "TCP/IP")]
        TCPIP,
        IPX,
        Modem,
        Serial,
        Lobby
    }
}
