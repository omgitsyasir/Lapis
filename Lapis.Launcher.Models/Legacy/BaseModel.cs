using Lapis.SDK.Models;
using System.ComponentModel.DataAnnotations;

namespace Lapis.Launcher.Legacy
{
    public abstract class BaseModel : IKeyedModel
    {
        [Key]
        public Guid Id { get; set; }
        
        [Display(Name = "Imported On")]
        public DateTime ImportedOn { get; set; }

        [Display(Name = "Created On")]
        public DateTime CreatedOn { get; set; }

        [Display(Name = "Updated On")]
        public DateTime UpdatedOn { get; set; }
    }
}
