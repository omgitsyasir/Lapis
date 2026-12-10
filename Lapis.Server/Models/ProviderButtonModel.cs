using Lapis.Server.Settings.Models;

namespace Lapis.Server.Models
{
    public class ProviderButtonModel
    {
        public required AuthenticationProvider Provider { get; set; }
        public required string Text { get; set; }
    }
}
