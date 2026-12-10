using Lapis.SDK.Extensions;
using Lapis.SDK.Helpers;
using Lapis.SDK.PowerShell.Models;
using System.Linq;
using System.Management.Automation;

namespace Lapis.SDK.PowerShell.Cmdlets
{
    [Cmdlet(VerbsCommon.Get, "PrimaryDisplay")]
    [OutputType(typeof(Screen))]
    public class GetPrimaryDisplayCmdlet : Cmdlet
    {
        protected override void ProcessRecord()
        {
            var screen = DisplayHelper.GetScreen();

            WriteObject(screen);
        }
    }
}
