using Lapis.Server.Settings.Models;

namespace Lapis.Server.Models
{
    public class ProviderButtonsModel
    {
        public IEnumerable<AuthenticationProvider> Providers { get; set; } = new List<AuthenticationProvider>();
        public string ReturnUrl { get; set; }
    }
}
