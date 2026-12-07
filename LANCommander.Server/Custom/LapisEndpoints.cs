using System.Security.Claims;
using LANCommander.Custom.Contracts;
using LANCommander.Custom.Contracts.Achievements;
using LANCommander.Custom.Contracts.Bridges;
using LANCommander.Server.Custom.Achievements;
using LANCommander.Server.Custom.Bridges;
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
public static class LapisEndpoints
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

        group.MapGet("/Games/{id:guid}/Achievements", GetAchievementsAsync);
        group.MapPost("/Games/{id:guid}/Achievements/Unlock", UnlockAchievementsAsync);
        group.MapGet("/Achievements/{id:guid}/Icon", GetAchievementIconAsync);

        return routes;
    }

    internal static IResult GetCapabilities() => TypedResults.Ok(new LapisCapabilities
    {
        Features = [LapisApi.Features.BridgeProfiles, LapisApi.Features.Achievements],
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

    internal static async Task<IResult> PutBridgeProfileAsync(
        [FromBody] BridgeProfileDocument document,
        [FromServices] BridgeProfileService profiles,
        CancellationToken cancellationToken)
    {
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

    /// <summary>The game exists and, for anyone but an administrator, is published.</summary>
    static async Task<bool> CanSeeGameAsync(
        Guid gameId,
        ClaimsPrincipal principal,
        GameService games,
        IDbContextFactory<DatabaseContext> databaseContextFactory,
        CancellationToken cancellationToken)
    {
        await using var context = await databaseContextFactory.CreateDbContextAsync(cancellationToken);

        if (!await context.Set<Game>().AnyAsync(g => g.Id == gameId, cancellationToken))
            return false;

        if (principal.IsInRole(RoleService.AdministratorRoleName))
            return true;

        return !(await games.GetUnpublishedGameIdsAsync()).Contains(gameId);
    }
}
