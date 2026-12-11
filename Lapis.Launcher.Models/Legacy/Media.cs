using Lapis.SDK.Enums;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy
{
    public class Media : BaseModel
    {
        public Guid FileId { get; set; }
        [MaxLength(64)]
        public string? Name { get; set; }
        public MediaType Type { get; set; }

        [MaxLength(2048)]
        public string? SourceUrl { get; set; }

        [MaxLength(255)]
        public string? MimeType { get; set; }

        [MaxLength(8)]
        public string Crc32 { get; set; }

        public int SortOrder { get; set; }

        /// <summary>The cached file, when it isn't at the media folder's <c>{FileId}-{Crc32}</c>.</summary>
        public string? LocalPath { get; set; }

        public Guid? GameId { get; set; }
        [JsonIgnore]
        public virtual Game? Game { get; set; }
        
        public Guid? UserId { get; set; }
        public virtual User? User { get; set; }
    }
}
