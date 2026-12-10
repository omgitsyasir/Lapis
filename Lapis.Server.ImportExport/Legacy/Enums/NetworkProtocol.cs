using System.ComponentModel.DataAnnotations;

namespace Lapis.Server.ImportExport.Legacy.Enums;

internal enum NetworkProtocol
{
    [Display(Name = "TCP/IP")]
    TCPIP,
    IPX,
    Modem,
    Serial,
    Lobby
}