using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy
{
    public abstract class BaseTaxonomyModel : BaseModel
    {
        public string Name { get; set; }
        [JsonIgnore]
        public virtual ICollection<Game> Games { get; set; } = new List<Game>();
    }
}
