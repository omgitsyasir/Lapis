using Lapis.SDK.Enums;
using Lapis.SDK.Helpers;
using System.Management.Automation;

namespace Lapis.SDK.PowerShell.Cmdlets
{
    [Cmdlet(VerbsCommon.Get, "Runtime")]
    [OutputType(typeof(RuntimePlatform))]
    public class GetRuntimeCmdlet : Cmdlet
    {
        protected override void ProcessRecord()
        {
            WriteObject(EnvironmentHelper.GetCurrentRuntime());
        }
    }
}
