using Lapis.SDK.Enums;
using System;
using System.Collections.Generic;
using System.Text;

namespace Lapis.SDK.Models
{
    public class SavePath : KeyedModel
    {
        public SavePathType Type { get; set; }
        public string Path { get; set; }
        public string WorkingDirectory { get; set; }
        public bool IsRegex { get; set; }
        public RuntimePlatform Platforms { get; set; }
        public IEnumerable<SavePathEntry> Entries { get; set; }
    }
}
