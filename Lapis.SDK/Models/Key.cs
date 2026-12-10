using Lapis.SDK.Enums;
using System;

namespace Lapis.SDK.Models
{
    public class Key : BaseModel
    {
        public string Value { get; set; }
        public KeyAllocationMethod? AllocationMethod { get; set; }
        public string ClaimedByMacAddress { get; set; }
        public string ClaimedByIpv4Address { get; set; }
        public string ClaimedByComputerName { get; set; }
        public DateTime? ClaimedOn { get; set; }
    }
}
