using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Files;
using KeeperAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace KeeperAssistant.Infrastructure.Services;

/// <summary>Роль вызывающего в контексте холста — производная от роли в кампании.</summary>
public sealed record CanvasAccess(CampaignRole Role, bool CanManage, bool CanCreateContent, bool CanMoveOwnToken)
{
    public bool CanView => true;
}

public sealed record CanvasOpResult(CanvasObject? Object, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static CanvasOpResult Ok(CanvasObject obj) => new(obj, null);

    public static CanvasOpResult Fail(string code) => new(null, code);
}

/// <summary>
/// Бесконечный холст кампании (ТЗ п. 4.3, Фаза 3): объекты (заметки, тексты, изображения,
/// токены, фигуры, связи, раздатки), права по ролям, флаг видимости «показать игрокам»,
/// блокировка, сетка, импорт/экспорт. Очистка по ролям выполняется на сервере: игрокам
/// уходят только объекты с VisibleToPlayers (ТЗ п. 7).
/// </summary>
public sealed class CanvasService(
    IDbContextFactory<AppDbContext> dbFactory,
    ICanvasFileStore files,
    ILogger<CanvasService> logger)
{
    private const double MaxCoordinate = 100_000;

    // ── Доступ ──

    /// <summary>Кампания, к которой относится объект холста (для прав по ролям); null — объекта нет.</summary>
    public async Task<Guid?> GetObjectCampaignAsync(Guid objectId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.CanvasObjects
            .Where(o => o.Id == objectId)
            .Join(db.CanvasBoards, o => o.BoardId, b => b.Id, (o, b) => b.CampaignId)
            .FirstOrDefaultAsync();
    }

    /// <summary>Роль пользователя в кампании и производные права на холст; null — не участник.</summary>
    public async Task<CanvasAccess?> GetAccessAsync(Guid campaignId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var member = await db.CampaignMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CampaignId == campaignId && m.UserId == userId);
        if (member is null) return null;

        var role = member.Role;
        bool canCreate = false, canMoveOwn = false;

        if (role == CampaignRole.Player)
        {
            canMoveOwn = true; // токен своего сыщика двигает всегда (ТЗ п. 4.3)
            var campaign = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == campaignId);
            canCreate = campaign?.Options.AllowPlayerCanvasEdits == true;
        }
        else if (role == CampaignRole.Keeper)
        {
            canCreate = true;
            canMoveOwn = true;
        }

        return new CanvasAccess(role, role == CampaignRole.Keeper, canCreate, canMoveOwn);
    }

    // ── Чтение ──

    /// <summary>Доска кампании (создаётся при первом обращении) с объектами, видимыми вызывающему.</summary>
    public async Task<(CanvasBoard Board, CanvasAccess Access)?> GetBoardForUserAsync(Guid campaignId, Guid userId)
    {
        var access = await GetAccessAsync(campaignId, userId);
        if (access is null) return null;

        var board = await EnsureBoardAsync(campaignId);

        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Entry(board).Collection(b => b.Objects).LoadAsync();

        if (!access.CanManage)
        {
            board.Objects = board.Objects.Where(o => o.VisibleToPlayers).ToList();
        }

        return (board, access);
    }

    /// <summary>Выборка отдельных объектов (дозагрузка после canvasChanged). Видимые вызывающему.</summary>
    public async Task<List<CanvasObject>> GetObjectsForUserAsync(Guid campaignId, Guid userId, IReadOnlyList<Guid> ids)
    {
        var access = await GetAccessAsync(campaignId, userId);
        if (access is null) return [];

        await using var db = await dbFactory.CreateDbContextAsync();
        var boardId = await db.CanvasBoards.Where(b => b.CampaignId == campaignId).Select(b => (Guid?)b.Id).FirstOrDefaultAsync();
        if (boardId is null) return [];

        var query = db.CanvasObjects.Where(o => o.BoardId == boardId && ids.Contains(o.Id));
        if (!access.CanManage) query = query.Where(o => o.VisibleToPlayers);

        return await query.AsNoTracking().ToListAsync();
    }

    // ── Создание ──

    public async Task<CanvasOpResult> CreateObjectAsync(
        Guid campaignId, Guid userId, CanvasAccess access,
        Guid objectId, string type, double x, double y, double w, double h, int z, CanvasObjectData data)
    {
        if (!CanvasObjectTypeNames.TryParse(type, out var objectType)) return CanvasOpResult.Fail("invalid_type");
        if (objectId == Guid.Empty) return CanvasOpResult.Fail("invalid_id");

        // Права на создание (ТЗ п. 4.3): Хранитель — всё; игрок — дополнение по настройке,
        // но токен своего сыщика разрешён всегда (найдёт адресата в ValidateTypeDataAsync);
        // наблюдатель — ничего.
        if (access.Role == CampaignRole.Observer) return CanvasOpResult.Fail("forbidden");
        if (!access.CanManage && objectType != CanvasObjectType.Token && !access.CanCreateContent)
        {
            return CanvasOpResult.Fail("forbidden");
        }

        data.Clamp();
        var error = await ValidateTypeDataAsync(campaignId, userId, access, objectType, data);
        if (error is not null) return CanvasOpResult.Fail(error);

        (x, y, w, h) = NormalizeGeometry(objectType, x, y, w, h, data);

        var board = await EnsureBoardAsync(campaignId);

        await using var db = await dbFactory.CreateDbContextAsync();
        var exists = await db.CanvasObjects.AnyAsync(o => o.Id == objectId);
        if (exists) return CanvasOpResult.Fail("duplicate_id");

        var author = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        var obj = new CanvasObject
        {
            Id = objectId,
            BoardId = board.Id,
            Type = objectType,
            X = x,
            Y = y,
            W = w,
            H = h,
            Z = z,
            Data = data,
            // Раздатка по смыслу «показана игрокам» (ТЗ п. 4.3); остальное создаёт Хранитель скрытым.
            VisibleToPlayers = access.CanManage
                ? objectType is CanvasObjectType.Handout
                : objectType is CanvasObjectType.Handout or CanvasObjectType.Note or CanvasObjectType.Text or CanvasObjectType.Image,
            Locked = false,
            CreatedBy = userId,
            CreatedByName = author?.DisplayName
        };

        db.CanvasObjects.Add(obj);
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return CanvasOpResult.Ok(obj);
    }

    // ── Обновление ──

    /// <summary>
    /// Точечное обновление. Хранитель меняет всё; игрок (при разрешённом дополнении холста) —
    /// только свои незаблокированные объекты и флаги видимости/блокировки не трогает;
    /// токен своего сыщика можно перемещать всегда (даже при выключенной настройке).
    /// Заблокированные объекты не двигаются ни кем (сначала Хранитель снимает блокировку).
    /// </summary>
    public async Task<CanvasOpResult> UpdateObjectAsync(
        Guid campaignId, Guid userId, CanvasAccess access, Guid objectId, CanvasUpdateRequest request)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var obj = await db.CanvasObjects.Include(o => o.Board).FirstOrDefaultAsync(o => o.Id == objectId && o.Board.CampaignId == campaignId);
        if (obj is null) return CanvasOpResult.Fail("not_found");

        if (!access.CanManage)
        {
            var isOwnToken = obj.Type == CanvasObjectType.Token && obj.Data.ActorId is { } actorId
                && await IsOwnActorAsync(db, campaignId, userId, actorId);

            if (!isOwnToken)
            {
                if (!access.CanCreateContent) return CanvasOpResult.Fail("forbidden");
                if (obj.CreatedBy != userId) return CanvasOpResult.Fail("forbidden");
            }

            // Токен своего сыщика можно только перемещать; видимость, блокировка и
            // перепривязка — инструменты Хранителя (ТЗ п. 4.3, 4.4).
            if (request.VisibleToPlayers is not null || request.Locked is not null) return CanvasOpResult.Fail("forbidden");

            if (obj.Locked) return CanvasOpResult.Fail("locked");
        }

        if (request.Data is not null)
        {
            var data = request.Data.Value.Deserialize<CanvasObjectData>(PayloadJson) ?? new CanvasObjectData();
            data.Clamp();
            var error = await ValidateTypeDataAsync(campaignId, userId, access, obj.Type, data, objectId);
            if (error is not null) return CanvasOpResult.Fail(error);

            var oldPath = obj.Data.ImagePath;

            if (!access.CanManage && obj.Type == CanvasObjectType.Token)
            {
                data.ActorId = obj.Data.ActorId; // перепривязка токена — только Хранитель
            }

            obj.Data = data;
            if (oldPath is not null && data.ImagePath != oldPath) files.Delete(oldPath);
        }

        (var x, var y, var w, var h) = (request.X, request.Y, request.W, request.H);
        if (x is not null) obj.X = ClampCoordinate(x.Value);
        if (y is not null) obj.Y = ClampCoordinate(y.Value);
        if (w is not null) obj.W = Math.Clamp(w.Value, 8, 8192);
        if (h is not null) obj.H = Math.Clamp(h.Value, 8, 8192);
        if (request.Z is not null) obj.Z = request.Z.Value;

        if (access.CanManage)
        {
            if (request.VisibleToPlayers is not null) obj.VisibleToPlayers = request.VisibleToPlayers.Value;
            if (request.Locked is not null) obj.Locked = request.Locked.Value;
        }

        if (obj.Type is CanvasObjectType.Shape && obj.Data.Shape is "line" or "arrow" && obj.Data.Points is { Length: 4 })
        {
            (obj.X, obj.Y, obj.W, obj.H) = BoundsOf(obj.Data.Points);
        }

        obj.UpdatedAt = DateTimeOffset.UtcNow;
        obj.Board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return CanvasOpResult.Ok(obj);
    }

    /// <summary>Перемещение нескольких объектов одним жестом (мультивыделение, ТЗ п. 4.3).</summary>
    public async Task<(List<Guid> Moved, string? ErrorCode)> MoveObjectsAsync(
        Guid campaignId, Guid userId, CanvasAccess access, IReadOnlyList<Guid> ids, double dx, double dy)
    {
        if (ids.Count == 0) return ([], null);
        if (Math.Abs(dx) > MaxCoordinate || Math.Abs(dy) > MaxCoordinate) return ([], "invalid_geometry");

        await using var db = await dbFactory.CreateDbContextAsync();
        var boardId = await db.CanvasBoards.Where(b => b.CampaignId == campaignId).Select(b => (Guid?)b.Id).FirstOrDefaultAsync();
        if (boardId is null) return ([], "not_found");

        var objects = await db.CanvasObjects.Where(o => o.BoardId == boardId && ids.Contains(o.Id)).ToListAsync();

        var moved = new List<Guid>();
        foreach (var obj in objects)
        {
            if (!access.CanManage)
            {
                var isOwnToken = obj.Type == CanvasObjectType.Token && obj.Data.ActorId is { } actorId
                    && await IsOwnActorAsync(db, campaignId, userId, actorId);

                var canEditOwn = access.CanCreateContent && obj.CreatedBy == userId;
                if (!isOwnToken && !canEditOwn) continue;
            }

            if (obj.Locked) continue;

            obj.X = ClampCoordinate(obj.X + dx);
            obj.Y = ClampCoordinate(obj.Y + dy);
            if (obj.Type is CanvasObjectType.Shape && obj.Data.Shape is "line" or "arrow" && obj.Data.Points is { Length: 4 })
            {
                obj.Data.Points = [obj.Data.Points[0] + dx, obj.Data.Points[1] + dy, obj.Data.Points[2] + dx, obj.Data.Points[3] + dy];
            }

            obj.UpdatedAt = DateTimeOffset.UtcNow;
            moved.Add(obj.Id);
        }

        if (moved.Count > 0)
        {
            await db.CanvasBoards.Where(b => b.Id == boardId)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.UpdatedAt, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        return (moved, null);
    }

    // ── Удаление ──

    /// <summary>Удаление объекта: связи, указывающие на него, обрываются вместе с ним.</summary>
    public async Task<(List<Guid> Removed, string? ErrorCode)> DeleteObjectAsync(
        Guid campaignId, Guid userId, CanvasAccess access, Guid objectId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var obj = await db.CanvasObjects.Include(o => o.Board).FirstOrDefaultAsync(o => o.Id == objectId && o.Board.CampaignId == campaignId);
        if (obj is null) return ([], "not_found");

        if (!access.CanManage && !(access.CanCreateContent && obj.CreatedBy == userId))
        {
            return ([], "forbidden");
        }

        var boardId = obj.BoardId;
        var imagePath = obj.Data.ImagePath;

        var connections = await db.CanvasObjects
            .Where(o => o.BoardId == boardId && o.Type == CanvasObjectType.Connection &&
                        (o.Data.FromId == objectId || o.Data.ToId == objectId))
            .ToListAsync();

        db.CanvasObjects.Remove(obj);
        db.CanvasObjects.RemoveRange(connections);
        await db.CanvasBoards.Where(b => b.Id == boardId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.UpdatedAt, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        if (imagePath is not null) files.Delete(imagePath);

        return ([objectId, .. connections.Select(c => c.Id)], null);
    }

    /// <summary>Токены, привязанные к актору, удаляются вместе с актором (Фаза 3: холст ↔ акторы).</summary>
    public async Task<List<Guid>> DeleteTokensOfActorAsync(Guid campaignId, Guid actorId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var boardId = await db.CanvasBoards.Where(b => b.CampaignId == campaignId).Select(b => (Guid?)b.Id).FirstOrDefaultAsync();
        if (boardId is null) return [];

        var tokens = await db.CanvasObjects
            .Where(o => o.BoardId == boardId && o.Data.ActorId == actorId)
            .ToListAsync();

        if (tokens.Count == 0) return [];

        var tokenIds = tokens.Select(t => t.Id).ToList();
        var connections = await db.CanvasObjects
            .Where(o => o.BoardId == boardId && o.Type == CanvasObjectType.Connection &&
                        (o.Data.FromId != null && tokenIds.Contains(o.Data.FromId.Value) ||
                         o.Data.ToId != null && tokenIds.Contains(o.Data.ToId.Value)))
            .ToListAsync();

        db.CanvasObjects.RemoveRange(tokens);
        db.CanvasObjects.RemoveRange(connections);
        await db.SaveChangesAsync();
        return [.. tokenIds, .. connections.Select(c => c.Id)];
    }

    // ── Сетка и импорт ──

    public async Task<CanvasOpResult> SetGridAsync(Guid campaignId, CanvasAccess access, bool gridVisible, int gridSize)
    {
        if (!access.CanManage) return CanvasOpResult.Fail("forbidden");

        var board = await EnsureBoardAsync(campaignId);
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Attach(board);
        board.GridVisible = gridVisible;
        board.GridSize = Math.Clamp(gridSize, 8, 200);
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return CanvasOpResult.Ok(null);
    }

    /// <summary>Импорт холста (ТЗ п. 3.9): замена всех объектов доски. Хранитель.</summary>
    public async Task<(int Imported, string? ErrorCode)> ImportAsync(
        Guid campaignId, CanvasAccess access, bool gridVisible, int gridSize, IReadOnlyList<CanvasObject> imported)
    {
        if (!access.CanManage) return (0, "forbidden");

        var board = await EnsureBoardAsync(campaignId);

        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Entry(board).Collection(b => b.Objects).LoadAsync();

        foreach (var old in board.Objects)
        {
            if (old.Data.ImagePath is not null) files.Delete(old.Data.ImagePath);
        }
        db.CanvasObjects.RemoveRange(board.Objects);

        var maxZ = 0;
        foreach (var item in imported)
        {
            if (!CanvasObjectTypeNames.TryParse(CanvasObjectTypeNames.Name(item.Type), out var type)) continue;

            item.Id = item.Id == Guid.Empty ? Guid.NewGuid() : item.Id;
            item.BoardId = board.Id;
            item.Board = null!;
            item.Data.Clamp();
            (item.X, item.Y, item.W, item.H) = NormalizeGeometry(type, item.X, item.Y, item.W, item.H, item.Data);
            item.Z = Math.Clamp(item.Z, 0, 1_000_000);
            maxZ = Math.Max(maxZ, item.Z);
            item.CreatedAt = DateTimeOffset.UtcNow;
            item.UpdatedAt = DateTimeOffset.UtcNow;
            db.CanvasObjects.Add(item);
        }

        board.GridVisible = gridVisible;
        board.GridSize = Math.Clamp(gridSize, 8, 200);
        board.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return (imported.Count, null);
    }

    // ── Внутреннее ──

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>Доска кампании; создаётся лениво при первом обращении (гонка закрывается уникальным индексом).</summary>
    private async Task<CanvasBoard> EnsureBoardAsync(Guid campaignId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var board = await db.CanvasBoards.FirstOrDefaultAsync(b => b.CampaignId == campaignId);
        if (board is not null) return board;

        board = new CanvasBoard { CampaignId = campaignId };
        db.CanvasBoards.Add(board);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            db.Entry(board).State = EntityState.Detached;
            board = await db.CanvasBoards.AsNoTracking().FirstAsync(b => b.CampaignId == campaignId);
        }

        return board;
    }

    private async Task<string?> ValidateTypeDataAsync(
        Guid campaignId, Guid userId, CanvasAccess access, CanvasObjectType type, CanvasObjectData data, Guid? selfId = null)
    {
        switch (type)
        {
            case CanvasObjectType.Shape:
                if (data.Shape is not ("rect" or "circle" or "line" or "arrow")) return "invalid_shape";
                break;

            case CanvasObjectType.Connection:
                if (data.FromId is not { } fromId || data.ToId is not { } toId) return "invalid_connection";
                if (fromId == toId) return "invalid_connection";
                if (fromId == selfId || toId == selfId) return "invalid_connection";
                await using (var db = await dbFactory.CreateDbContextAsync())
                {
                    var boardId = await db.CanvasBoards.Where(b => b.CampaignId == campaignId)
                        .Select(b => (Guid?)b.Id).FirstOrDefaultAsync();
                    if (boardId is not null)
                    {
                        var endpointIds = await db.CanvasObjects.Where(o => o.BoardId == boardId &&
                                (o.Id == fromId || o.Id == toId)).Select(o => o.Id).ToListAsync();
                        if (endpointIds.Count < 2) return "invalid_connection";
                    }
                }

                break;

            case CanvasObjectType.Token:
                if (data.ActorId is not { } actorId) return "invalid_token";
                await using (var db = await dbFactory.CreateDbContextAsync())
                {
                    var actor = await db.Actors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actorId && a.CampaignId == campaignId);
                    if (actor is null) return "invalid_token";
                    // Игрок ставит токен только своего сыщика; Хранитель — любого актора.
                    if (!access.CanManage && actor.PlayerId != userId) return "forbidden";
                }

                break;

            case CanvasObjectType.Image:
                if (string.IsNullOrWhiteSpace(data.ImagePath) ||
                    !data.ImagePath.StartsWith("uploads/canvas/", StringComparison.Ordinal) ||
                    data.ImagePath.Contains(".."))
                {
                    return "invalid_image";
                }

                break;

            case CanvasObjectType.Note:
            case CanvasObjectType.Text:
            case CanvasObjectType.Handout:
                break;

            default:
                return "invalid_type";
        }

        return null;
    }

    private static (double X, double Y, double W, double H) NormalizeGeometry(
        CanvasObjectType type, double x, double y, double w, double h, CanvasObjectData data)
    {
        x = ClampCoordinate(x);
        y = ClampCoordinate(y);
        w = Math.Clamp(w, 8, 8192);
        h = Math.Clamp(h, 8, 8192);

        if (type == CanvasObjectType.Shape && data.Shape is "line" or "arrow" && data.Points is { Length: 4 })
        {
            (x, y, w, h) = BoundsOf(data.Points);
        }

        return (x, y, w, h);
    }

    private static (double X, double Y, double W, double H) BoundsOf(double[] points)
    {
        var x = Math.Min(points[0], points[2]);
        var y = Math.Min(points[1], points[3]);
        var w = Math.Max(8, Math.Abs(points[2] - points[0]));
        var h = Math.Max(8, Math.Abs(points[3] - points[1]));
        return (ClampCoordinate(x), ClampCoordinate(y), Math.Clamp(w, 8, 8192), Math.Clamp(h, 8, 8192));
    }

    private static double ClampCoordinate(double value) => Math.Clamp(value, -MaxCoordinate, MaxCoordinate);

    private static async Task<bool> IsOwnActorAsync(AppDbContext db, Guid campaignId, Guid userId, Guid actorId) =>
        await db.Actors.AnyAsync(a => a.Id == actorId && a.CampaignId == campaignId && a.PlayerId == userId);

    // ── DTO ──

    public static CanvasObjectDto ToDto(CanvasObject o) => new(
        o.Id,
        CanvasObjectTypeNames.Name(o.Type),
        o.X,
        o.Y,
        o.W,
        o.H,
        o.Z,
        o.VisibleToPlayers,
        o.Locked,
        o.CreatedBy,
        o.CreatedByName,
        JsonSerializer.SerializeToElement(o.Data, PayloadJson),
        o.UpdatedAt);

    public static CanvasPermissionsDto ToPermissions(CanvasAccess access) => new(
        access.CanManage,
        access.CanCreateContent,
        access.CanMoveOwnToken,
        access.CanView);
}
