using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Lapis.Server.Data.Models
{
    [Table("UserTokens")]
    public class UserToken : IdentityUserToken<Guid> { }
}
