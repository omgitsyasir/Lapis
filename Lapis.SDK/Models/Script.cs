using Lapis.SDK.Enums;
using System;
using System.Collections.Generic;
using System.Text;

namespace Lapis.SDK.Models
{
    public class Script : BaseModel
    {
        public ScriptType Type { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public bool RequiresAdmin { get; set; }
        public RuntimePlatform Platforms { get; set; }
        public string Contents { get; set; }
    }
}
