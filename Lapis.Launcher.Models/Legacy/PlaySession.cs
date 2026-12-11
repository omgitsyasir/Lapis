using System;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy
{
    public class PlaySession : BaseModel
    {
        public DateTime? Start { get; set; }
        public DateTime? End { get; set; }
        public Guid? GameId { get; set; }
        [JsonIgnore]
        public virtual Game? Game { get; set; }
        public Guid UserId { get; set; }
    }
}
