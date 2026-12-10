using System.ComponentModel.DataAnnotations;

namespace Lapis.SDK.Enums
{
    public enum KeyAllocationMethod
    {
        [Display(Name = "MAC Address")]
        MacAddress,
        [Display(Name = "User Account")]
        UserAccount
    }
}
