using System.ComponentModel.DataAnnotations;

namespace Lapis.Server.ImportExport.Legacy.Enums;

public enum GameType
{
    [Display(Name = "Main Game")]
    MainGame,
    Expansion,
    [Display(Name = "Standalone Expansion")]
    StandaloneExpansion,
    Mod,
    [Display(Name = "Standalone Mod")]
    StandaloneMod
}