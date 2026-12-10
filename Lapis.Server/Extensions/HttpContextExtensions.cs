using Lapis.Server.Services;
using Lapis.Server.Services.Models;
using Lapis.Server.Settings.Models;
using Microsoft.AspNetCore.Authentication;

namespace Lapis.Server.Extensions
{
    public static class HttpContextExtensions
    {
        public static IEnumerable<AuthenticationProvider> GetExternalProviders(this HttpContext context)
        {
            var settingsProvider = context.RequestServices.GetRequiredService<SettingsProvider<Settings.Settings>>();
            
            return settingsProvider.CurrentValue.Server.Authentication.AuthenticationProviders;
        }

        public static async Task<bool> IsProviderSupportedAsync(this HttpContext context, string provider)
        {
            return true;
        }
    }
}
