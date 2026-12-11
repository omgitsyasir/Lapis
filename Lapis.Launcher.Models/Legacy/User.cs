using System.Text.Json.Serialization;

namespace Lapis.Launcher.Legacy;
public class User : BaseModel
{
    public string? UserName { get; set; }
    public string? Alias { get; set; }
    public Media? Avatar { get; set; }
    public Library? Library { get; set; }

    [JsonIgnore]
    
    public string? GetUserNameSafe => Alias ?? UserName;
}