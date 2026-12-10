using Lapis.SDK.Enums;

namespace Lapis.Server.Services.Models
{
    public class MediaGrabberOptions
    {
        public MediaType Type { get; set; }
        public string Search { get; set; }
        public bool MultiSelect { get; set; }
    }
}
