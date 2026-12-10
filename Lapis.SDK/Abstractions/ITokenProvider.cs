using System.Threading.Tasks;
using Lapis.SDK.Models;

namespace Lapis.SDK.Abstractions;

public interface ITokenProvider
{
    void SetToken(AuthToken token);
    AuthToken GetToken();
}