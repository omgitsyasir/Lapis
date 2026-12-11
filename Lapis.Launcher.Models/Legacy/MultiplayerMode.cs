using Lapis.SDK.Enums;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy
{
    public class MultiplayerMode : BaseModel
    {
        public MultiplayerType Type { get; set; }
        public NetworkProtocol NetworkProtocol { get; set; }
        public string? Description { get; set; }
        public int MinPlayers { get; set; }
        public int MaxPlayers { get; set; }
        public int Spectators { get; set; }
        public Guid? GameId { get; set; }
        [JsonIgnore]
        public virtual Game? Game { get; set; }
    }
}
