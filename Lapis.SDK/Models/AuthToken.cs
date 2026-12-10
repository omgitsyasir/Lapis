using System;
using System.Collections.Generic;
using System.Text;

namespace Lapis.SDK.Models
{
    public class AuthToken
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public DateTime Expiration { get; set; }
    }
}
