using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Lapis.Server.Data.Models
{
    [Table("UserLogins")]
    public class UserLogin : IdentityUserLogin<Guid> { }
}
