using System;
using System.Threading.Tasks;

namespace Lapis.SDK.PowerShell;

public interface IScriptDebugContext
{
    Guid SessionId { get; set; }
    Task ExecuteAsync(string script);
}