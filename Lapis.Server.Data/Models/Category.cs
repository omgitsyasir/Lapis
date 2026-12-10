using System.ComponentModel.DataAnnotations.Schema;

namespace Lapis.Server.Data.Models
{
    [Table("Categories")]
    public class Category : BaseTaxonomyModel
    {
        public Category Parent { get; set; }
        public ICollection<Category> Children { get; set; }
    }
}
