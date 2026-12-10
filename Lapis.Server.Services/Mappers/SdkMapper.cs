using Lapis.SDK.Enums;
using Riok.Mapperly.Abstractions;

namespace Lapis.Server.Services.Mappers
{
    /// <summary>
    /// Mapperly mapper for Data.Models.* -> SDK.Models.* (and the handful of reverse maps that
    /// AutoMapper's MappingProfile declared via ReverseMap). Replaces the AutoMapper runtime mapper.
    /// Fully-qualified type names are used deliberately: Mapperly's generator does not handle
    /// namespace aliases correctly, and short names collide between SDK.Models and Data.Models.
    /// </summary>
    [Mapper(AllowNullPropertyAssignment = true)]
    public partial class SdkMapper
    {
        // ---- Simple 1:1 element maps ------------------------------------------------------------
        public partial Lapis.SDK.Models.Archive ToSdk(Lapis.Server.Data.Models.Archive source);
        public partial Lapis.SDK.Models.Company ToSdk(Lapis.Server.Data.Models.Company source);
        public partial Lapis.SDK.Models.Collection ToSdk(Lapis.Server.Data.Models.Collection source);
        public partial Lapis.SDK.Models.Engine ToSdk(Lapis.Server.Data.Models.Engine source);
        public partial Lapis.SDK.Models.GameSave ToSdk(Lapis.Server.Data.Models.GameSave source);
        public partial Lapis.SDK.Models.Genre ToSdk(Lapis.Server.Data.Models.Genre source);
        public partial Lapis.SDK.Models.Key ToSdk(Lapis.Server.Data.Models.Key source);
        public partial Lapis.SDK.Models.Media ToSdk(Lapis.Server.Data.Models.Media source);
        public partial Lapis.SDK.Models.MultiplayerMode ToSdk(Lapis.Server.Data.Models.MultiplayerMode source);
        public partial Lapis.SDK.Models.Platform ToSdk(Lapis.Server.Data.Models.Platform source);
        public partial Lapis.SDK.Models.PlaySession ToSdk(Lapis.Server.Data.Models.PlaySession source);
        public partial Lapis.SDK.Models.ServerConsole ToSdk(Lapis.Server.Data.Models.ServerConsole source);
        public partial Lapis.SDK.Models.ServerHttpPath ToSdk(Lapis.Server.Data.Models.ServerHttpPath source);
        public partial Lapis.SDK.Models.SavePath ToSdk(Lapis.Server.Data.Models.SavePath source);
        public partial Lapis.SDK.Models.Script ToSdk(Lapis.Server.Data.Models.Script source);
        public partial Lapis.SDK.Models.Tool ToSdk(Lapis.Server.Data.Models.Tool source);
        public partial Lapis.SDK.Models.User ToSdk(Lapis.Server.Data.Models.User source);
        public partial Lapis.SDK.Models.GameCustomField ToSdk(Lapis.Server.Data.Models.GameCustomField source);
        public partial Lapis.SDK.Models.GameExternalId ToSdk(Lapis.Server.Data.Models.GameExternalId source);
        public partial Lapis.SDK.Models.AuthenticationProvider ToSdk(Lapis.Server.Settings.Models.AuthenticationProvider source);

        // Tag has a reverse map in AutoMapper.
        public partial Lapis.SDK.Models.Tag ToSdk(Lapis.Server.Data.Models.Tag source);
        public partial Lapis.Server.Data.Models.Tag ToData(Lapis.SDK.Models.Tag source);

        // ---- GameVersion (flatten related Archive) ---------------------------------------------
        [MapProperty(new[] { "Archive", "Id" }, new[] { nameof(Lapis.SDK.Models.GameVersion.ArchiveId) })]
        [MapProperty(new[] { "Archive", "CompressedSize" }, new[] { nameof(Lapis.SDK.Models.GameVersion.CompressedSize) })]
        [MapProperty(new[] { "Archive", "UncompressedSize" }, new[] { nameof(Lapis.SDK.Models.GameVersion.UncompressedSize) })]
        public partial Lapis.SDK.Models.GameVersion ToSdk(Lapis.Server.Data.Models.GameVersion source);

        // ---- Server (break Game <-> Server cycle) ----------------------------------------------
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Server.Game))]
        public partial Lapis.SDK.Models.Server ToSdk(Lapis.Server.Data.Models.Server source);

        // ---- Action (IsPrimaryAction is only read from old servers) ----------------------------
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Action.IsPrimaryAction))]
        public partial Lapis.SDK.Models.Action ToSdk(Lapis.Server.Data.Models.Action source);

        [MapperIgnoreSource(nameof(Lapis.SDK.Models.Action.IsPrimaryAction))]
        public partial Lapis.Server.Data.Models.Action ToData(Lapis.SDK.Models.Action source);

        // ---- Redistributable (computed Version + filtered Scripts) -----------------------------
        [UserMapping(Default = false)]
        [MapProperty(nameof(Lapis.Server.Data.Models.Redistributable.Scripts), nameof(Lapis.SDK.Models.Redistributable.Scripts), Use = nameof(MapNonPackageScripts))]
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Redistributable.Version))]
        private partial Lapis.SDK.Models.Redistributable ToSdkCore(Lapis.Server.Data.Models.Redistributable source);

        [UserMapping(Default = true)]
        public Lapis.SDK.Models.Redistributable ToSdk(Lapis.Server.Data.Models.Redistributable source)
        {
            var result = ToSdkCore(source);
            result.Version = MapperFunctions.LatestArchiveVersion(source.Archives);
            return result;
        }

        // ---- Game -> SDK.Game ------------------------------------------------------------------
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.DependentGames), nameof(Lapis.SDK.Models.Game.DependentGames), Use = nameof(DependentGameIds))]
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.Scripts), nameof(Lapis.SDK.Models.Game.Scripts), Use = nameof(MapNonPackageScripts))]
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.Collections), nameof(Lapis.SDK.Models.Game.Collections), Use = nameof(MapCollections))]
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.Engine), nameof(Lapis.SDK.Models.Game.Engine), Use = nameof(EngineOrNull))]
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Game.InLibrary))]
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Game.InstallDirectory))]
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.Game.Saves))]
        public partial Lapis.SDK.Models.Game ToSdk(Lapis.Server.Data.Models.Game source);

        // ---- Game -> SDK.DepotGame -------------------------------------------------------------
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.Media), nameof(Lapis.SDK.Models.DepotGame.Cover), Use = nameof(CoverMedia))]
        [MapperIgnoreTarget(nameof(Lapis.SDK.Models.DepotGame.InLibrary))]
        public partial Lapis.SDK.Models.DepotGame ToDepotGame(Lapis.Server.Data.Models.Game source);

        // ---- Game -> EntityReference -----------------------------------------------------------
        [MapProperty(nameof(Lapis.Server.Data.Models.Game.Title), nameof(Lapis.SDK.Models.EntityReference.Name))]
        public partial Lapis.SDK.Models.EntityReference ToEntityReference(Lapis.Server.Data.Models.Game source);

        [MapProperty(nameof(Lapis.SDK.Models.Game.Title), nameof(Lapis.SDK.Models.EntityReference.Name))]
        public partial Lapis.SDK.Models.EntityReference ToEntityReference(Lapis.SDK.Models.Game source);

        // ---- ChatMessage (hand-written; SDK type has required/init members) --------------------
        public Lapis.SDK.Models.ChatMessage ToSdk(Lapis.Server.Data.Models.ChatMessage source)
            => new()
            {
                Id = source.Id,
                UserId = source.CreatedBy.Id,
                UserName = source.CreatedBy.UserName,
                SentOn = source.CreatedOn,
                Content = source.Content,
            };

        public Lapis.Server.Data.Models.ChatMessage ToData(Lapis.SDK.Models.ChatMessage source)
            => new()
            {
                Id = source.Id,
                Content = source.Content,
                CreatedBy = new Lapis.Server.Data.Models.User
                {
                    Id = source.UserId,
                    UserName = source.UserName,
                },
            };

        // ---- ChatThread (hand-written; required/init + computed LastActivityOn) -----------------
        public Lapis.SDK.Models.ChatThread ToSdk(Lapis.Server.Data.Models.ChatThread source)
            => new()
            {
                Id = source.Id,
                Name = source.Name,
                LastActivityOn = source.Messages != null && source.Messages.Count > 0
                    ? source.Messages.Max(m => m.CreatedOn)
                    : source.UpdatedOn,
                Participants = source.Participants != null
                    ? source.Participants.Select(ToSdk).ToList()
                    : new List<Lapis.SDK.Models.User>(),
            };

        public partial Lapis.Server.Data.Models.ChatThread ToData(Lapis.SDK.Models.ChatThread source);

        // ---- Queryable projections (preserve EF server-side SELECT) ----------------------------
        // Only pure/expression-translatable targets get projections. Targets whose maps use custom
        // user methods or computed members (Game, Redistributable, Server, ChatThread, ChatMessage)
        // must be materialized then mapped in-memory instead.
        public partial IQueryable<Lapis.SDK.Models.Archive> ProjectToSdkArchive(IQueryable<Lapis.Server.Data.Models.Archive> source);
        public partial IQueryable<Lapis.SDK.Models.GameSave> ProjectToSdkGameSave(IQueryable<Lapis.Server.Data.Models.GameSave> source);
        public partial IQueryable<Lapis.SDK.Models.User> ProjectToSdkUser(IQueryable<Lapis.Server.Data.Models.User> source);
        public partial IQueryable<Lapis.SDK.Models.Script> ProjectToSdkScript(IQueryable<Lapis.Server.Data.Models.Script> source);

        // ---- Collection helpers with parity semantics ------------------------------------------
        public IEnumerable<Lapis.SDK.Models.Archive> ToSdkList(IEnumerable<Lapis.Server.Data.Models.Archive>? source)
            => source == null ? null! : source.Select(ToSdk);

        // ---- User mappings (reused via Use = ...) ----------------------------------------------
        [UserMapping(Default = false)]
        private IEnumerable<Lapis.SDK.Models.Script>? MapNonPackageScripts(ICollection<Lapis.Server.Data.Models.Script>? scripts)
            => scripts == null ? null : scripts.Where(s => s.Type != ScriptType.Package).Select(ToSdk);

        [UserMapping(Default = false)]
        private IEnumerable<Guid>? DependentGameIds(ICollection<Lapis.Server.Data.Models.Game>? games)
            => games?.Select(g => g.Id);

        // Collections is declared non-nullable on the entity, so Mapperly would otherwise skip the
        // null guard; EF leaves the navigation null when it is not Include()d (e.g. the game list
        // endpoint), which would NRE. Guard it here to match the other unloaded-nav helpers.
        [UserMapping(Default = false)]
        private IEnumerable<Lapis.SDK.Models.Collection>? MapCollections(ICollection<Lapis.Server.Data.Models.Collection>? collections)
            => collections?.Select(ToSdk);

        [UserMapping(Default = false)]
        private Lapis.SDK.Models.Engine? EngineOrNull(Lapis.Server.Data.Models.Engine? engine)
            => engine == null ? null : ToSdk(engine);

        [UserMapping(Default = false)]
        private Lapis.SDK.Models.Media? CoverMedia(ICollection<Lapis.Server.Data.Models.Media>? media)
        {
            var cover = media?.FirstOrDefault(m => m.Type == MediaType.Cover);
            return cover == null ? null : ToSdk(cover);
        }
    }
}
