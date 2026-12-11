
namespace Lapis.Launcher.Legacy
{
    public class Category : BaseTaxonomyModel
    {
        public virtual Category Parent { get; set; }
        public virtual ICollection<Category> Children { get; set; } = new List<Category>();
    }
}
