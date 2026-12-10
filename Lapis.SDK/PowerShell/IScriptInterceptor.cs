using System.Threading.Tasks;

namespace Lapis.SDK.PowerShell;

public interface IScriptInterceptor
{
    Task<bool> ExecuteAsync(PowerShellScript script);
}