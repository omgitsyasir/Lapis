using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy;
public class GameExternalId : BaseModel
{
    public Guid? GameId { get; set; }
    [JsonIgnore]
    public virtual Game? Game { get; set; }

    [MaxLength(64)]
    public string Provider { get; set; }

    [MaxLength(256)]
    public string ExternalId { get; set; }
}
