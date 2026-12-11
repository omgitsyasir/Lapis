
namespace Lapis.Launcher.Legacy
{
    public class Redistributable : BaseModel
    {
        public string Name { get; set; }
        public string? Description { get; set; }
        public string? Notes { get; set; }
        public virtual ICollection<Game>? Games { get; set; } = new List<Game>();
    }
}
