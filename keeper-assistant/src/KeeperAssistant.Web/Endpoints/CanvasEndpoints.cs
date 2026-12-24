using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Files;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Antiforgery;
using System.Security.Claims;
using System.Text.Json;

namespace KeeperAssistant.Web.Endpoints;

/// <summary>
/// API бесконечного холста (ТЗ п. 4.3, Фаза 3): доска с объектами, создание/обновление/
/// удаление/перемещение объектов, настройки сетки, импорт/экспорт JSON, загрузка
/// изображений и их выдача. Очистка по ролям — в CanvasService: игрокам уходят только
/// объекты с флагом «показан игрокам» (ТЗ п. 7). После каждой мутации — canvasChanged
/// в эфир (идентификаторы; содержимое каждый дозапрашивает своей, очищенной копией).
/// </summary>
public static class CanvasEndpoints
{
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapCanvasEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").RequireAuthorization();

        group.MapGet("/campaigns/{id:guid}/canvas", GetBoardAsync);
        group.MapGet("/campaigns/{id:guid}/canvas/objects", GetObjectsAsync);
        group.MapPost("/campaigns/{id:guid}/canvas/objects", CreateObjectAsync);
        group.MapPost("/campaigns/{id:guid}/canvas/move", MoveObjectsAsync);
        group.MapPost("/campaigns/{id:guid}/canvas/grid", SetGridAsync);
        group.MapPost("/campaigns/{id:guid}/canvas/import", ImportAsync);
        group.MapGet("/campaigns/{id:guid}/canvas/export", ExportAsync);
        group.MapPost("/campaigns/{id:guid}/canvas/images", UploadImageAsync);
        group.MapPost("/canvas/objects/{id:guid}/update", UpdateObjectAsync);
        group.MapPost("/canvas/objects/{id:guid}/delete", DeleteObjectAsync);
        group.MapGet("/canvas/files/{name}", GetFileAsync);

        return app;
    }

    private static Guid? GetUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static async Task<string?> ValidateAntiforgeryAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return "invalid_xsrf";
        }
    }

    private static IResult Error(int status, string code) => Results.Json(new ApiErrorDto(code), statusCode: status);

    private static async Task<IResult> GetBoardAsync(Guid id, ClaimsPrincipal user, CanvasService canvas)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var board = await canvas.GetBoardForUserAsync(id, userId.Value);
        if (board is null) return Error(404, "not_found");

        var (data, access) = board.Value;
        return Results.Json(new CanvasBoardDto(
            id,
            data.GridVisible,
            data.GridSize,
            CanvasService.ToPermissions(access),
            data.Objects.OrderBy(o => o.Z).Select(CanvasService.ToDto).ToList()));
    }

    /// <summary>Дозагрузка изменившихся объектов после canvasChanged: каждый получает свою,
    /// очищенную по ролям, копию (невидимые объекты не возвращаются — клиент удаляет их локально).</summary>
    private static async Task<IResult> GetObjectsAsync(
        Guid id, ClaimsPrincipal user, CanvasService canvas, Guid[] ids)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");
        if (ids.Length == 0 || ids.Length > 64) return Error(400, "invalid_ids");

        var objects = await canvas.GetObjectsForUserAsync(id, userId.Value, ids);
        return Results.Json(objects.OrderBy(o => o.Z).Select(CanvasService.ToDto).ToList());
    }

    private static async Task<IResult> CreateObjectAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CanvasCreateRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await canvas.GetAccessAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var data = request.Data.Deserialize<CanvasObjectData>(PayloadJson) ?? new CanvasObjectData();
        var result = await canvas.CreateObjectAsync(
            id, userId.Value, access, request.Id, request.Type, request.X, request.Y, request.W, request.H, request.Z, data);

        if (!result.Succeeded)
        {
            var status = result.ErrorCode switch
            {
                "forbidden" => 403,
                "not_found" => 404,
                _ => 400 // invalid_type/shape/token/connection/image/id, duplicate_id, invalid_geometry
            };
            return Error(status, result.ErrorCode!);
        }

        await broadcaster.CanvasObjectsChangedAsync(id, CanvasChangeKind.Upsert, [request.Id]);
        return Results.Json(CanvasService.ToDto(result.Object!));
    }

    private static async Task<IResult> UpdateObjectAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CanvasUpdateRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var campaignId = await canvas.GetObjectCampaignAsync(id);
        if (campaignId is null) return Error(404, "not_found");

        var access = await canvas.GetAccessAsync(campaignId.Value, userId.Value);
        if (access is null) return Error(404, "not_found");

        var result = await canvas.UpdateObjectAsync(campaignId.Value, userId.Value, access, id, request);
        if (!result.Succeeded) return Error(result.ErrorCode == "not_found" ? 404 : result.ErrorCode == "locked" ? 409 : 403, result.ErrorCode!);

        await broadcaster.CanvasObjectsChangedAsync(campaignId.Value, CanvasChangeKind.Upsert, [id]);
        return Results.Json(CanvasService.ToDto(result.Object!));
    }

    private static async Task<IResult> DeleteObjectAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var campaignId = await canvas.GetObjectCampaignAsync(id);
        if (campaignId is null) return Error(404, "not_found");

        var access = await canvas.GetAccessAsync(campaignId.Value, userId.Value);
        if (access is null) return Error(404, "not_found");

        var (removed, errorCode) = await canvas.DeleteObjectAsync(campaignId.Value, userId.Value, access, id);
        if (errorCode is not null) return Error(errorCode == "not_found" ? 404 : 403, errorCode);

        await broadcaster.CanvasObjectsChangedAsync(campaignId.Value, CanvasChangeKind.Delete, removed);
        return Results.Json(new { ok = true, removed });
    }

    private static async Task<IResult> MoveObjectsAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CanvasMoveRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await canvas.GetAccessAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var (moved, errorCode) = await canvas.MoveObjectsAsync(id, userId.Value, access, request.Ids, request.Dx, request.Dy);
        if (errorCode is not null) return Error(400, errorCode);

        if (moved.Count > 0)
        {
            await broadcaster.CanvasObjectsChangedAsync(id, CanvasChangeKind.Upsert, moved);
        }

        return Results.Json(new { ok = true, moved });
    }

    private static async Task<IResult> SetGridAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CanvasGridRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await canvas.GetAccessAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var result = await canvas.SetGridAsync(id, access, request.GridVisible, request.GridSize);
        if (!result.Succeeded) return Error(403, result.ErrorCode!);

        await broadcaster.CanvasObjectsChangedAsync(id, CanvasChangeKind.Resync, []);
        return Results.Json(new { ok = true });
    }

    private static async Task<IResult> ImportAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery, CanvasImportRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await canvas.GetAccessAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        if (request.Objects.Count > 500) return Error(400, "too_many_objects");

        var imported = new List<CanvasObject>();
        foreach (var dto in request.Objects)
        {
            if (!CanvasObjectTypeNames.TryParse(dto.Type, out var type)) return Error(400, "invalid_type");

            imported.Add(new CanvasObject
            {
                Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
                Type = type,
                X = dto.X,
                Y = dto.Y,
                W = dto.W,
                H = dto.H,
                Z = dto.Z,
                VisibleToPlayers = dto.VisibleToPlayers,
                Locked = dto.Locked,
                Data = dto.Data.Deserialize<CanvasObjectData>(PayloadJson) ?? new CanvasObjectData()
            });
        }

        var (count, errorCode) = await canvas.ImportAsync(id, access, request.GridVisible, request.GridSize, imported);
        if (errorCode is not null) return Error(403, errorCode);

        await broadcaster.CanvasObjectsChangedAsync(id, CanvasChangeKind.Resync, []);
        return Results.Json(new { ok = true, imported = count });
    }

    private static async Task<IResult> ExportAsync(Guid id, ClaimsPrincipal user, CanvasService canvas)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var board = await canvas.GetBoardForUserAsync(id, userId.Value);
        if (board is null) return Error(404, "not_found");

        var (data, access) = board.Value;
        if (!access.CanManage) return Error(403, "forbidden"); // экспорт — бэкап Хранителя (ТЗ п. 3.9)

        var payload = new CanvasImportRequest(
            data.GridVisible,
            data.GridSize,
            data.Objects.OrderBy(o => o.Z).Select(CanvasService.ToDto).ToList());

        return Results.Json(new
        {
            version = 3,
            exportedAt = DateTimeOffset.UtcNow,
            board = payload
        });
    }

    private static async Task<IResult> UploadImageAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, CanvasService canvas,
        ICanvasFileStore files, IFormFile file)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await canvas.GetAccessAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");
        if (!access.CanCreateContent) return Error(403, "forbidden");

        if (file.Length == 0) return Error(400, "empty_file");
        if (file.Length > CanvasFileStore.MaxLength) return Error(400, "file_too_large");

        var contentType = CanvasFileStore.NormalizeContentType(file.ContentType);
        if (contentType is null) return Error(400, "unsupported_format");

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var path = await files.SaveImageAsync(Guid.NewGuid(), buffer.ToArray(), contentType);

        return Results.Json(new { path, fileName = file.FileName });
    }

    private static IResult GetFileAsync(string name, ICanvasFileStore files)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return Error(400, "invalid_name");
        }

        var image = files.Open($"uploads/canvas/{name}");
        if (image is null) return Error(404, "not_found");

        return Results.Stream(image.Content, image.ContentType);
    }
}
