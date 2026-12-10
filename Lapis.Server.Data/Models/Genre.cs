using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace Lapis.Server.Data.Models
{
    [Table("Genres")]
    public class Genre : BaseTaxonomyModel
    {
    }
}
