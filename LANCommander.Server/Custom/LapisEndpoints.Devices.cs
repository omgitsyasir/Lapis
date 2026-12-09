using System.Security.Claims;
using LANCommander.Custom.Contracts.ConfigPaths;
using LANCommander.Custom.Contracts.Devices;
using LANCommander.Custom.Contracts.Saves;
using LANCommander.Server.Custom.ConfigPaths;
using LANCommander.Server.Custom.Data;
using LANCommander.Server.Custom.Devices;
using LANCommander.Server.Custom.Saves;
using LANCommander.Server.Data;
using LANCommander.Server.Data.Models;
using LANCommander.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LANCommander.Server.Custom;

/// <summary>Devices, saves with their branches and contents, play sessions with devices, and config paths.</summary>
public static partial class LapisEndpoints
{
    static void MapDeviceAndSaveEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/Devices", GetDevicesAsync);
        group.MapPost("/Devices/Register", RegisterDeviceAsync);
        group.MapPut("/Devices/{deviceId:guid}", RenameDeviceAsync);
        group.MapDelete("/Devices/{deviceId:guid}", DeleteDeviceAsync);
        group.MapPost("/Devices/{deviceId:guid}/Link", LinkDeviceAsync);

        group.MapGet("/Games/{id:guid}/Saves", GetGameSavesAsync);
        group.MapGet("/Saves/{id:guid}/Contents", GetSaveContentsAsync);
        group.MapGet("/Games/{id:guid}/PlaySessions", GetGamePlaySessionsAsync);

        group.MapGet("/Games/{id:guid}/ConfigPaths", GetConfigPathsAsync);
        group.MapPut("/Games/{id:guid}/ConfigPaths", PutConfigPathsAsync).RequireAuthorization(RoleService.AdministratorRoleName);
    }

    static async Task<User?> GetUserAsync(ClaimsPrincipal principal, UserService users) =>
        principal.Identity?.Name is { } userName ? await users.GetAsync(userName) : null;

    internal static async Task<IResult> GetDevicesAsync(ClaimsPrincipal principal, [FromServices] UserService users, [FromServices] ClientDeviceService devices, CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        return TypedResults.Ok(new ClientDevicesResponse { Devices = await devices.ListAsync(user.Id, cancellationToken) });
    }

    internal static async Task<IResult> RegisterDeviceAsync(
        [FromBody] ClientDeviceRegisterRequest request,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] ClientDeviceService devices,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        if (request == null || request.DeviceId == Guid.Empty)
            return TypedResults.BadRequest("A device id is required.");

        request.Name = ClientDeviceService.CleanName(request.Name);
        var device = await devices.RegisterAsync(user.Id, request, cancellationToken);

        return TypedResults.Ok(ClientDeviceService.ToInfo(device, 0));
    }

    internal static async Task<IResult> RenameDeviceAsync(
        Guid deviceId,
        [FromBody] ClientDeviceRenameRequest request,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] ClientDeviceService devices,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        if (ClientDeviceService.CleanName(request?.Name) == null)
            return TypedResults.BadRequest("A device needs a name.");

        return await devices.RenameAsync(user.Id, deviceId, request!.Name, cancellationToken) is { } device
            ? TypedResults.Ok(device)
            : TypedResults.NotFound();
    }

    internal static async Task<IResult> DeleteDeviceAsync(
        Guid deviceId,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] ClientDeviceService devices,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        return await devices.DeleteAsync(user.Id, deviceId, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    internal static async Task<IResult> LinkDeviceAsync(
        Guid deviceId,
        [FromBody] ClientDeviceLinkRequest request,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] ClientDeviceService devices,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        return await devices.LinkAsync(user.Id, deviceId, request?.FromDeviceId ?? Guid.Empty, cancellationToken) is { } device
            ? TypedResults.Ok(device)
            : TypedResults.NotFound();
    }

    internal static async Task<IResult> GetGameSavesAsync(
        Guid id,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] LapisSaveService saves,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        return TypedResults.Ok(await saves.GetGameSavesAsync(user.Id, id, cancellationToken));
    }

    internal static async Task<IResult> GetSaveContentsAsync(
        Guid id,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] LapisSaveService saves,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        return await saves.GetContentsAsync(user.Id, principal.IsInRole(RoleService.AdministratorRoleName), id, cancellationToken) is { } save
            ? TypedResults.Ok(save)
            : TypedResults.NotFound();
    }

    internal static async Task<IResult> GetGamePlaySessionsAsync(
        Guid id,
        ClaimsPrincipal principal,
        [FromServices] UserService users,
        [FromServices] IDbContextFactory<DatabaseContext> upstreamFactory,
        [FromServices] LapisDatabase database,
        CancellationToken cancellationToken)
    {
        if (await GetUserAsync(principal, users) is not { } user)
            return TypedResults.Unauthorized();

        await using var upstream = await upstreamFactory.CreateDbContextAsync(cancellationToken);

        var sessions = await upstream.Set<PlaySession>().AsNoTracking()
            .Where(s => s.UserId == user.Id && s.GameId == id)
            .OrderByDescending(s => s.Start)
            .Take(500)
            .Select(s => new PlaySessionInfo { Id = s.Id, Start = s.Start, End = s.End })
            .ToListAsync(cancellationToken);

        var ids = sessions.Select(s => s.Id).ToList();

        await using var context = await database.CreateAsync(cancellationToken);

        var devices = await context.PlaySessionDevices.AsNoTracking().Include(p => p.ClientDevice)
            .Where(p => ids.Contains(p.PlaySessionId))
            .ToDictionaryAsync(p => p.PlaySessionId, cancellationToken);

        foreach (var session in sessions)
        {
            if (devices.TryGetValue(session.Id, out var device) && device.ClientDevice != null)
            {
                session.DeviceId = device.ClientDevice.DeviceId;
                session.DeviceName = device.ClientDevice.Name;
            }
        }

        return TypedResults.Ok(new GamePlaySessionsResponse { GameId = id, Sessions = sessions });
    }

    internal static async Task<IResult> GetConfigPathsAsync(
        Guid id,
        ClaimsPrincipal principal,
        [FromServices] GameService games,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        [FromServices] GameConfigPathService configPaths,
        CancellationToken cancellationToken)
    {
        if (!await CanSeeGameAsync(id, principal, games, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        return TypedResults.Ok(await configPaths.GetResponseAsync(id, cancellationToken));
    }

    internal static async Task<IResult> PutConfigPathsAsync(
        Guid id,
        [FromBody] GameConfigPathsRequest request,
        [FromServices] IDbContextFactory<DatabaseContext> databaseContextFactory,
        [FromServices] GameConfigPathService configPaths,
        CancellationToken cancellationToken)
    {
        if (!await GameExistsAsync(id, databaseContextFactory, cancellationToken))
            return TypedResults.NotFound();

        try
        {
            return TypedResults.Ok(await configPaths.PutAsync(id, request ?? new GameConfigPathsRequest(), cancellationToken));
        }
        catch (GameConfigPathValidationException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["configPaths"] = ex.Errors.ToArray() });
        }
    }
}
