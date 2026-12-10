using System.Collections.Generic;

namespace Lapis.SDK.Models
{
    public class InstallPlan
    {
        public List<InstallPlanItem> Items { get; set; } = new();
    }
}
