
namespace Lapis.Launcher.Legacy;

public class Library : BaseModel
{
    public Guid UserId { get; set; }
    public User User { get; set; }
    public virtual ICollection<Game> Games { get; set; } = new List<Game>();
}