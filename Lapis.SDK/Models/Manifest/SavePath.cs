using System;
using System.Collections.Generic;
using Lapis.SDK.Enums;

namespace Lapis.SDK.Models.Manifest
{
    public class SavePath : BaseModel
    {
        public Guid Id { get; set; }
        public SavePathType Type { get; set; }
        public string Path { get; set; }
        public string WorkingDirectory { get; set; }
        public bool IsRegex { get; set; }
        public RuntimePlatform Platforms { get; set; }
        public IEnumerable<SavePathEntry> Entries { get; set; }
    }
}
