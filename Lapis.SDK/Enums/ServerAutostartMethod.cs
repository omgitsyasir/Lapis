using System.ComponentModel.DataAnnotations;

namespace Lapis.SDK.Enums
{
    public enum ServerAutostartMethod
    {
        [Display(Name = "On Application Start")]
        OnApplicationStart,
        [Display(Name = "On Player Activity")]
        OnPlayerActivity
    }
}
