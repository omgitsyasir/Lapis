using Lapis.SDK.Models;

namespace Lapis.SDK.Providers;

public class AuthenticationProvider
{
    private AuthToken _token { get; set; }

    public AuthToken GetToken()
    {
        return _token;
    }
}