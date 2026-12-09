using System.Security.Claims;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Bridges;
using LANCommander.Server.Custom.Steam;
using LANCommander.Server.Data;
using LANCommander.Server.Data.Models;
using LANCommander.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom;

/// <summary>
/// The Lapis launcher API under <c>/api/Custom</c> (<see cref="LapisApi.Routes"/>). Every response
/// carries <see cref="LapisApi.VersionHeader"/>; launchers feature-detect through
/// <see cref="LapisApi.Routes.Capabilities"/>.
/// </summary>
public static partial class LapisEndpoints
{
    public static IEndpointRouteBuilder MapLapisEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(LapisApi.Routes.Base)
            .RequireAuthorization()
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers[LapisApi.VersionHeader] = LapisApi.Version.ToString();
                return await next(context);
            })
            .WithTags("Lapis");

        group.MapGet("/Capabilities", GetCapabilities).AllowAnonymous();

        group.MapGet("/BridgeProfile", GetBridgeProfileAsync);
        group.MapPut("/BridgeProfile", PutBridgeProfileAsync).RequireAuthorization(RoleService.AdministratorRoleName);
        group.MapDelete("/BridgeProfile", DeleteBridgeProfileAsync).RequireAuthorization(RoleService.AdministratorRoleName);

        group.MapGet("/Games/{id:guid}/Achievements", GetAchievementsAsync);
        group.MapPost("/Games/{id:guid}/Achievements/Unlock", UnlockAchievementsAsync);
        group.MapPost("/Games/{id:guid}/Achievements/Progress", ReportAchievementProgressAsync);
        group.MapGet("/Achievements/{id:guid}/Icon", GetAchievementIconAsync);
        group.MapGet("/Games/{id:guid}/Achievements/SteamSettings.zip", GetSteamSettingsAsync).RequireAuthorization(RoleService.AdministratorRoleName);
        group.MapPost("/Games/{id:guid}/Achievements/ImportFromArchive", ImportAchievementsFromArchiveAsync).RequireAuthorization(RoleService.AdministratorRoleName);

        MapDeviceAndSaveEndpoints(group);

        // Called by the server itself when the media search downloads a Steam trailer; signed, loopback only
        group.MapGet(SteamTrailerRemuxer.RemuxRoute, RemuxSteamTrailerAsync).AllowAnonymous().ExcludeFromDescription();

        return routes;
    }

    internal static async Task RemuxSteamTrailerAsync(
        HttpContext context,
        string? src,
        string? sig,
        [FromServices] SteamTrailerRemuxer remuxer,
        [FromServices] MediaToolService tools,
        CancellationToken cancellationToken)
    {
        var remote = context.Connection.RemoteIpAddress;

        if (remote == null || !System.Net.IPAddress.IsLoopback(remote) || !SteamTrailerRemuxer.Verify(src, sig)
            || !SteamStoreClient.IsSteamHost(src) || !SteamTrailerRemuxer.IsHls(src!))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (await SteamTrailerRemuxer.FindFfmpegAsync(tools) is not { } ffmpeg)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsync("ffmpeg is not installed (Settings, Media tools).", cancellationToken);
            return;
        }

        context.Response.ContentType = "video/mp4";
        await remuxer.RemuxToStreamAsync(ffmpeg, src!, context.Response.Body, cancellationToken);
    }

    internal static IResult GetCapabilities() => TypedResults.Ok(new LapisCapabilities
    {
        Features = [LapisApi.Features.BridgeProfiles, LapisApi.Features.Achievements, LapisApi.Features.AchievementArchiveImport,
            LapisApi.Features.AchievementProgress, LapisApi.Features.Devices, LapisApi.Features.SaveBranches, LapisApi.Features.ConfigPaths],
    });

    internal static async Task<IResult> GetBridgeProfileAsync(
        Guid? gameId,
        ClaimsPrincipal principal,
        [FromServices] BridgeProfileService profiles,
        [FromServices] GameService games,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        if (gameId is { } id && !await CanSeeGameAsync(id, principal, games, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        return TypedResults.Ok(await profiles.GetEffectiveAsync(gameId, cancellationToken));
    }

    /// <summary>Saves the default profile, or with <c>?gameId=</c> (which wins over the body's) a game's override.</summary>
    internal static async Task<IResult> PutBridgeProfileAsync(
        Guid? gameId,
        [FromBody] BridgeProfileDocument document,
        [FromServices] BridgeProfileService profiles,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        if (gameId != null)
            document.GameId = gameId;

        if (document.GameId is { } id && !await GameExistsAsync(id, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        try
        {
            await profiles.SaveAsync(document, cancellationToken);
            return TypedResults.NoContent();
        }
        catch (BridgeProfileValidationException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["profile"] = ex.Errors.ToArray() });
        }
    }

    /// <summary>Removes a game's override (<c>?gameId=</c> is required; the default can't be deleted).</summary>
    internal static async Task<IResult> DeleteBridgeProfileAsync(
        Guid? gameId,
        [FromServices] BridgeProfileService profiles,
        CancellationToken cancellationToken)
    {
        if (gameId is not { } id)
            return TypedResults.BadRequest("Name the game with ?gameId=; the default profile can't be deleted.");

        return await profiles.DeleteForGameAsync(id, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    internal static async Task<IResult> GetSteamSettingsAsync(
        Guid id,
        [FromServices] GoldbergSteamSettingsExporter exporter,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        if (!await GameExistsAsync(id, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        try
        {
            return TypedResults.File(await exporter.ExportAsync(id, cancellationToken), "application/zip", "steam_settings.zip");
        }
        catch (AchievementImportException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>
    /// Imports the game's <c>steam_settings/achievements.json</c> and icons from its latest archive, as the
    /// game's Achievements page does: 404 for an unknown game, 409 when the archive has nothing to import.
    /// </summary>
    internal static async Task<IResult> ImportAchievementsFromArchiveAsync(
        Guid id,
        [FromServices] GoldbergAchievementImporter importer,
        [FromServices] AchievementService achievements,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        if (!await GameExistsAsync(id, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        try
        {
            var result = await importer.ImportFromArchiveAsync(id, cancellationToken);
            var schema = await achievements.GetSchemaAsync(id, cancellationToken);

            return TypedResults.Ok(new AchievementArchiveImportResponse
            {
                Imported = result.Added,
                Updated = result.Updated,
                Total = schema.Count,
                IconsSaved = result.IconsSaved,
                NotInSource = [.. result.NotInSource],
                Warnings = [.. result.Warnings],
            });
        }
        catch (AchievementImportException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    internal static async Task<IResult> GetAchievementsAsync(
        Guid id,
        ClaimsPrincipal principal,
        [FromServices] AchievementService achievements,
        [FromServices] UserService users,
        [FromServices] GameService games,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        var user = principal.Identity?.Name is { } userName ? await users.GetAsync(userName) : null;

        if (user == null)
            return TypedResults.Unauthorized();

        if (!await CanSeeGameAsync(id, principal, games, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        return TypedResults.Ok(await achievements.GetForUserAsync(id, user.Id, cancellationToken));
    }

    internal static async Task<IResult> UnlockAchievementsAsync(
        Guid id,
        [FromBody] AchievementUnlockRequest request,
        ClaimsPrincipal principal,
        [FromServices] AchievementService achievements,
        [FromServices] UserService users,
        [FromServices] GameService games,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        var user = principal.Identity?.Name is { } userName ? await users.GetAsync(userName) : null;

        if (user == null)
            return TypedResults.Unauthorized();

        if (!await CanSeeGameAsync(id, principal, games, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        if (request?.Unlocks is not { Count: > 0 and <= 1000 })
            return TypedResults.BadRequest("Send between 1 and 1000 unlocks.");

        return TypedResults.Ok(await achievements.UnlockAsync(id, user.Id, request.Unlocks, cancellationToken));
    }

    internal static async Task<IResult> ReportAchievementProgressAsync(
        Guid id,
        [FromBody] AchievementProgressRequest request,
        ClaimsPrincipal principal,
        [FromServices] AchievementService achievements,
        [FromServices] UserService users,
        [FromServices] GameService games,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        var user = principal.Identity?.Name is { } userName ? await users.GetAsync(userName) : null;

        if (user == null)
            return TypedResults.Unauthorized();

        if (!await CanSeeGameAsync(id, principal, games, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        if (request?.Progress is not { Count: > 0 and <= 1000 })
            return TypedResults.BadRequest("Send between 1 and 1000 progress updates.");

        return TypedResults.Ok(await achievements.ReportProgressAsync(id, user.Id, request.Progress, cancellationToken));
    }

    internal static async Task<IResult> GetAchievementIconAsync(
        Guid id,
        string? variant,
        [FromServices] AchievementService achievements,
        CancellationToken cancellationToken)
    {
        var icon = await achievements.GetIconAsync(id, string.Equals(variant, "gray", StringComparison.OrdinalIgnoreCase), cancellationToken);

        return icon is { } found
            ? TypedResults.PhysicalFile(found.Path, found.MimeType, enableRangeProcessing: false)
            : TypedResults.NotFound();
    }

    internal static async Task<bool> GameExistsAsync(Guid gameId, IDbContextFactory<DatabaseContext> databaseContextFactory, CancellationToken cancellationToken)
    {
        await using var context = await databaseContextFactory.CreateDbContextAsync(cancellationToken);

        return await context.Set<Game>().AnyAsync(g => g.Id == gameId, cancellationToken);
    }

    /// <summary>The game exists and, for anyone but an administrator, is published.</summary>
    internal static async Task<bool> CanSeeGameAsync(
        Guid gameId,
        ClaimsPrincipal principal,
        GameService games,
        IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        if (!await GameExistsAsync(gameId, databaseContextFactory, cancellationToken))
            return false;

        if (principal.IsInRole(RoleService.AdministratorRoleName))
            return true;

        return !(await games.GetUnpublishedGameIdsAsync()).Contains(gameId);
    }
}
