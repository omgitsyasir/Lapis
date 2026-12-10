using System;
using System.Collections.Generic;
using System.Text;
using Lapis.SDK.Enums;

namespace Lapis.SDK.Models
{
    public class GameSave : BaseModel
    {
        public Guid UserId { get; set; }
        public long Size { get; set; }
        public RuntimePlatform Platforms { get; set; }
        public virtual User User { get; set; }
    }
}
