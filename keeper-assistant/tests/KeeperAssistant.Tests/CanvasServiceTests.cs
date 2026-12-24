using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Files;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Фаза 3: бесконечный холст — права (Хранитель / игрок / наблюдатель), флаг
/// видимости «показан игрокам», блокировка, правила типов (токены и связи),
/// перемещение мультивыделением, импорт/экспорт, чистка токенов при удалении актора.
/// </summary>
public class CanvasServiceTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly RecordingBroadcaster _broadcaster = new();
    private readonly InMemoryCanvasFileStore _files = new();

    private readonly CampaignService _campaigns;
    private readonly CanvasService _canvas;

    private readonly Guid _keeperId;
    private readonly Guid _playerId;
    private readonly Guid _player2Id;
    private readonly Guid _observerId;
    private readonly Guid _outsiderId;
    private readonly Guid _campaignId;
    private readonly Guid _ownActorId;
    private readonly Guid _otherActorId;

    public CanvasServiceTests()
    {
        _campaigns = new CampaignService(_db.Factory, new PasswordHasher<User>(), NullLogger<CampaignService>.Instance);
        _canvas = new CanvasService(_db.Factory, _files, NullLogger<CanvasService>.Instance);

        var seed = SeedAsync().GetAwaiter().GetResult();
        (_keeperId, _playerId, _player2Id, _observerId, _outsiderId, _campaignId, _ownActorId, _otherActorId) = seed;
    }

    private async Task<(Guid, Guid, Guid, Guid, Guid, Guid, Guid, Guid)> SeedAsync()
    {
        var keeper = new User { DisplayName = "Игорь Хранитель", Email = "keeper@example.com" };
        var player = new User { DisplayName = "Вера Игрок" };
        var player2 = new User { DisplayName = "Миша Игрок" };
        var observer = new User { DisplayName = "Слава Наблюдатель" };
        var outsider = new User { DisplayName = "Посторонний" };

        _db.Context.Users.AddRange(keeper, player, player2, observer, outsider);
        await _db.Context.SaveChangesAsync();

        var created = await _campaigns.CreateAsync(keeper.Id, "Улики в кабинете", null, "1920-е");
        Assert.True(created.Succeeded);
        var campaign = created.Campaign!;

        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = campaign.Id, UserId = player.Id, Role = CampaignRole.Player });
        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = campaign.Id, UserId = player2.Id, Role = CampaignRole.Player });
        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = campaign.Id, UserId = observer.Id, Role = CampaignRole.Observer });
        await _db.Context.SaveChangesAsync();

        // Сыщики: один привязан к Вере, другой — к Мише.
        var ownActor = new Actor { CampaignId = campaign.Id, Type = ActorType.Pc, Name = "Вера", PlayerId = player.Id };
        var otherActor = new Actor { CampaignId = campaign.Id, Type = ActorType.Pc, Name = "Миша", PlayerId = player2.Id };
        _db.Context.Actors.AddRange(ownActor, otherActor);
        await _db.Context.SaveChangesAsync();

        return (keeper.Id, player.Id, player2.Id, observer.Id, outsider.Id, campaign.Id, ownActor.Id, otherActor.Id);
    }

    private static CanvasObjectData Data(Action<CanvasObjectData>? setup = null)
    {
        var data = new CanvasObjectData();
        setup?.Invoke(data);
        return data;
    }

    // ── Видимость по ролям (ТЗ п. 4.3: «что видят игроки, а что только Хранитель») ──

    [Fact]
    public async Task Player_Sees_Only_VisibleToPlayers_Objects()
    {
        var visible = await CreateAsync(_keeperId, "note", x: 10, visible: true);
        await CreateAsync(_keeperId, "note", x: 20, visible: false); // скрытая заметка Хранителя

        var keeperBoard = await _canvas.GetBoardForUserAsync(_campaignId, _keeperId);
        Assert.Equal(2, keeperBoard!.Value.Board.Objects.Count);
        Assert.True(keeperBoard.Value.Access.CanManage);

        var playerBoard = await _canvas.GetBoardForUserAsync(_campaignId, _playerId);
        var playerObjects = playerBoard!.Value.Board.Objects;
        Assert.Single(playerObjects);
        Assert.Equal(visible, playerObjects.Single().Id);
        Assert.False(playerBoard.Value.Access.CanManage);
        Assert.False(playerBoard.Value.Access.CanCreateContent); // настройка по умолчанию выключена

        var observerBoard = await _canvas.GetBoardForUserAsync(_campaignId, _observerId);
        Assert.Single(observerBoard!.Value.Board.Objects);
        Assert.False(observerBoard.Value.Access.CanCreateContent);

        Assert.Null(await _canvas.GetBoardForUserAsync(_campaignId, _outsiderId));
    }

    [Fact]
    public async Task GetObjectsForUser_Hides_Invisible_From_Player()
    {
        var visible = await CreateAsync(_keeperId, "text", visible: true);
        var hidden = await CreateAsync(_keeperId, "text", visible: false);

        var forKeeper = await _canvas.GetObjectsForUserAsync(_campaignId, _keeperId, [visible, hidden]);
        Assert.Equal(2, forKeeper.Count);

        var forPlayer = await _canvas.GetObjectsForUserAsync(_campaignId, _playerId, [visible, hidden]);
        Assert.Single(forPlayer);
        Assert.Equal(visible, forPlayer.Single().Id);
    }

    // ── Права игроков (ТЗ п. 4.3: «перемещать токены своего сыщика, добавлять заметки — по настройке») ──

    [Fact]
    public async Task Player_Without_Setting_Cannot_Create_Notes()
    {
        var access = await _canvas.GetAccessAsync(_campaignId, _playerId);
        var result = await _canvas.CreateObjectAsync(_campaignId, _playerId, access!, Guid.NewGuid(),
            "note", 0, 0, 200, 120, 1, Data(d => d.Text = "заметка"));

        Assert.False(result.Succeeded);
        Assert.Equal("forbidden", result.ErrorCode);
    }

    [Fact]
    public async Task Player_With_Setting_Creates_Note_VisibleToPlayers()
    {
        await EnablePlayerCanvasEditsAsync();

        var access = await _canvas.GetAccessAsync(_campaignId, _playerId);
        Assert.True(access!.CanCreateContent);

        var id = Guid.NewGuid();
        var result = await _canvas.CreateObjectAsync(_campaignId, _playerId, access, id,
            "note", 5, 5, 200, 120, 1, Data(d => d.Text = "я видела его в доках"));

        Assert.True(result.Succeeded);
        Assert.True(result.Object!.VisibleToPlayers); // дополнения игроков видят все
        Assert.Equal(_playerId, result.Object.CreatedBy);
    }

    [Fact]
    public async Task Player_Can_Move_Own_Token_But_Not_Others()
    {
        var ownToken = await CreateAsync(_keeperId, "token", visible: true,
            data: Data(d => d.ActorId = _ownActorId));
        var otherToken = await CreateAsync(_keeperId, "token", visible: true,
            data: Data(d => d.ActorId = _otherActorId));

        var access = await _canvas.GetAccessAsync(_campaignId, _playerId);

        var ownMove = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, ownToken,
            new CanvasUpdateRequest(100, 100, null, null, null, null, null, null));
        Assert.True(ownMove.Succeeded);
        Assert.Equal(100, ownMove.Object!.X);

        var otherMove = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, otherToken,
            new CanvasUpdateRequest(200, 200, null, null, null, null, null, null));
        Assert.Equal("forbidden", otherMove.ErrorCode);
    }

    [Fact]
    public async Task Player_Cannot_Set_Visibility_Or_Lock_Or_Retoken()
    {
        await EnablePlayerCanvasEditsAsync();
        var access = await _canvas.GetAccessAsync(_campaignId, _playerId);

        var note = await CreateAsync(_playerId, "note", visible: true);

        var visibility = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, note,
            new CanvasUpdateRequest(null, null, null, null, null, null, VisibleToPlayers: false, null));
        Assert.Equal("forbidden", visibility.ErrorCode);

        var @lock = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, note,
            new CanvasUpdateRequest(null, null, null, null, null, null, null, Locked: true));
        Assert.Equal("forbidden", @lock.ErrorCode);
    }

    [Fact]
    public async Task Player_Edits_And_Deletes_Own_Note_Only()
    {
        await EnablePlayerCanvasEditsAsync();

        var own = await CreateAsync(_playerId, "note", visible: true);
        var keepers = await CreateAsync(_keeperId, "note", visible: true);

        var access = await _canvas.GetAccessAsync(_campaignId, _playerId);

        var editOwn = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, own,
            new CanvasUpdateRequest(null, null, null, null, null,
                Data: JsonSerializer.SerializeToElement(new { text = "обновлено" }), null, null));
        Assert.True(editOwn.Succeeded);

        var editForeign = await _canvas.UpdateObjectAsync(_campaignId, _playerId, access!, keepers,
            new CanvasUpdateRequest(null, null, null, null, null,
                Data: JsonSerializer.SerializeToElement(new { text = "взлом" }), null, null));
        Assert.Equal("forbidden", editForeign.ErrorCode);

        var deleteOwn = await _canvas.DeleteObjectAsync(_campaignId, _playerId, access!, own);
        Assert.Null(deleteOwn.ErrorCode);

        var deleteForeign = await _canvas.DeleteObjectAsync(_campaignId, _playerId, access!, keepers);
        Assert.Equal("forbidden", deleteForeign.ErrorCode);
    }

    [Fact]
    public async Task Observer_Cannot_Modify_Anything()
    {
        var note = await CreateAsync(_keeperId, "note", visible: true);
        var access = await _canvas.GetAccessAsync(_campaignId, _observerId);

        var update = await _canvas.UpdateObjectAsync(_campaignId, _observerId, access!, note,
            new CanvasUpdateRequest(1, 1, null, null, null, null, null, null));
        Assert.Equal("forbidden", update.ErrorCode);

        var move = await _canvas.MoveObjectsAsync(_campaignId, _observerId, access!, [note], 5, 5);
        Assert.Empty(move.Moved);

        var grid = await _canvas.SetGridAsync(_campaignId, access!, false, 30);
        Assert.Equal("forbidden", grid.ErrorCode);
    }

    // ── Блокировка (ТЗ п. 4.3: «блокировка объекта от перемещения») ──

    [Fact]
    public async Task Locked_Object_Is_Untouchable_Until_Keeper_Unlocks()
    {
        await EnablePlayerCanvasEditsAsync();

        // Заметка автора-игрока: Хранитель блокирует её — игрок теряет возможность двигать.
        var note = await CreateAsync(_playerId, "note", visible: true);

        var playerAccess = await _canvas.GetAccessAsync(_campaignId, _playerId);
        var keeperAccess = await _canvas.GetAccessAsync(_campaignId, _keeperId);

        // Хранитель блокирует.
        var lockResult = await _canvas.UpdateObjectAsync(_campaignId, _keeperId, keeperAccess!, note,
            new CanvasUpdateRequest(null, null, null, null, null, null, null, Locked: true));
        Assert.True(lockResult.Succeeded);

        // Автор двигать заблокированное не может.
        var playerMove = await _canvas.UpdateObjectAsync(_campaignId, _playerId, playerAccess!, note,
            new CanvasUpdateRequest(50, 50, null, null, null, null, null, null));
        Assert.Equal("locked", playerMove.ErrorCode);

        // Чужое игроку и так запрещено — раньше права, потом замок.
        var keepersNote = await CreateAsync(_keeperId, "note", visible: true);
        var foreignMove = await _canvas.UpdateObjectAsync(_campaignId, _playerId, playerAccess!, keepersNote,
            new CanvasUpdateRequest(50, 50, null, null, null, null, null, null));
        Assert.Equal("forbidden", foreignMove.ErrorCode);

        // Снятие блокировки — Хранитель, затем движение автора работает.
        var unlock = await _canvas.UpdateObjectAsync(_campaignId, _keeperId, keeperAccess!, note,
            new CanvasUpdateRequest(null, null, null, null, null, null, null, Locked: false));
        Assert.True(unlock.Succeeded);

        var move = await _canvas.MoveObjectsAsync(_campaignId, _playerId, playerAccess!, [note], 30, 30);
        Assert.Single(move.Moved);
    }

    // ── Типы объектов: токены и связи ──

    [Fact]
    public async Task Token_Must_Reference_Campaign_Actor()
    {
        var access = await _canvas.GetAccessAsync(_campaignId, _keeperId);

        var stranger = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, Guid.NewGuid(),
            "token", 0, 0, 64, 64, 1, Data(d => d.ActorId = Guid.NewGuid()));
        Assert.Equal("invalid_token", stranger.ErrorCode);

        var ok = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, Guid.NewGuid(),
            "token", 0, 0, 64, 64, 1, Data(d => d.ActorId = _ownActorId));
        Assert.True(ok.Succeeded);

        // Игрок ставит токен только своего сыщика.
        var playerAccess = await _canvas.GetAccessAsync(_campaignId, _playerId);
        var foreign = await _canvas.CreateObjectAsync(_campaignId, _playerId, playerAccess!, Guid.NewGuid(),
            "token", 0, 0, 64, 64, 1, Data(d => d.ActorId = _otherActorId));
        Assert.Equal("forbidden", foreign.ErrorCode);
    }

    [Fact]
    public async Task Connection_Requires_Existing_Endpoints_And_Dies_With_Object()
    {
        var a = await CreateAsync(_keeperId, "note", visible: true);
        var b = await CreateAsync(_keeperId, "note", visible: true);
        var access = await _canvas.GetAccessAsync(_campaignId, _keeperId);

        var broken = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, Guid.NewGuid(),
            "connection", 0, 0, 0, 0, 0, Data(d => { d.FromId = a; d.ToId = Guid.NewGuid(); }));
        Assert.Equal("invalid_connection", broken.ErrorCode);

        var connId = Guid.NewGuid();
        var conn = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, connId,
            "connection", 0, 0, 0, 0, 0, Data(d => { d.FromId = a; d.ToId = b; d.Text = "ведёт к складу"; }));
        Assert.True(conn.Succeeded);

        // Удаление объекта обрывает связи: ушли и объект, и связь.
        var (removed, _) = await _canvas.DeleteObjectAsync(_campaignId, _keeperId, access!, a);
        Assert.Contains(a, removed);
        Assert.Contains(connId, removed);
    }

    // ── Мультивыделение (ТЗ п. 4.3) ──

    [Fact]
    public async Task Batch_Move_Moves_Available_And_Skips_Forbidden()
    {
        await EnablePlayerCanvasEditsAsync();

        var ownNote = await CreateAsync(_playerId, "note", visible: true);
        var keepersNote = await CreateAsync(_keeperId, "note", visible: true);
        var playerAccess = await _canvas.GetAccessAsync(_campaignId, _playerId);

        var (moved, errorCode) = await _canvas.MoveObjectsAsync(
            _campaignId, _playerId, playerAccess!, [ownNote, keepersNote], 15, -10);

        Assert.Null(errorCode);
        Assert.Equal([ownNote], moved);

        var own = await _db.Context.CanvasObjects.AsNoTracking().FirstAsync(o => o.Id == ownNote);
        Assert.Equal(15, own.X);
        Assert.Equal(-10, own.Y);

        var foreign = await _db.Context.CanvasObjects.AsNoTracking().FirstAsync(o => o.Id == keepersNote);
        Assert.Equal(0, foreign.X);
    }

    // ── Сетка и импорт/экспорт (ТЗ п. 3.9) ──

    [Fact]
    public async Task Import_Replaces_Board_For_Keeper_Only()
    {
        await CreateAsync(_keeperId, "note", visible: true);
        var access = await _canvas.GetAccessAsync(_campaignId, _keeperId);

        var imported = new List<CanvasObject>
        {
            new() { Type = CanvasObjectType.Note, X = 1, Y = 2, W = 200, H = 100, Z = 1, VisibleToPlayers = true, Data = Data(d => d.Text = "из бэкапа") },
            new() { Type = CanvasObjectType.Note, X = 3, Y = 4, W = 200, H = 100, Z = 2, VisibleToPlayers = false, Data = new CanvasObjectData() }
        };

        var (count, errorCode) = await _canvas.ImportAsync(_campaignId, access!, true, 50, imported);
        Assert.Null(errorCode);
        Assert.Equal(2, count);

        var board = await _canvas.GetBoardForUserAsync(_campaignId, _keeperId);
        Assert.Equal(2, board!.Value.Board.Objects.Count);
        Assert.True(board.Value.Board.GridVisible);
        Assert.Equal(50, board.Value.Board.GridSize);

        // Игрок импортом не распоряжается.
        var playerAccess = await _canvas.GetAccessAsync(_campaignId, _playerId);
        var (playerCount, playerError) = await _canvas.ImportAsync(_campaignId, playerAccess!, false, 40, []);
        Assert.Equal("forbidden", playerError);
        Assert.Equal(0, playerCount);
    }

    // ── Чистка при удалении актора (Фаза 3: холст ↔ акторы) ──

    [Fact]
    public async Task Deleting_Actor_Removes_Its_Tokens_And_Connections()
    {
        var token = await CreateAsync(_keeperId, "token", visible: true, data: Data(d => d.ActorId = _ownActorId));
        var another = await CreateAsync(_keeperId, "note", visible: true);
        var access = await _canvas.GetAccessAsync(_campaignId, _keeperId);

        var conn = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, Guid.NewGuid(),
            "connection", 0, 0, 0, 0, 0, Data(d => { d.FromId = token; d.ToId = another; }));
        Assert.True(conn.Succeeded);

        var removed = await _canvas.DeleteTokensOfActorAsync(_campaignId, _ownActorId);
        Assert.Contains(token, removed);
        Assert.Contains(conn.Object!.Id, removed);

        var left = await _canvas.GetObjectsForUserAsync(_campaignId, _keeperId, [token, another, conn.Object!.Id]);
        Assert.Single(left);
        Assert.Equal(another, left.Single().Id);
    }

    [Fact]
    public async Task Create_Is_Idempotent_On_Same_Client_Id()
    {
        var access = await _canvas.GetAccessAsync(_campaignId, _keeperId);
        var id = Guid.NewGuid();

        var first = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, id,
            "note", 0, 0, 200, 120, 1, Data(d => d.Text = "первая"));
        Assert.True(first.Succeeded);

        var retry = await _canvas.CreateObjectAsync(_campaignId, _keeperId, access!, id,
            "note", 10, 10, 200, 120, 2, Data(d => d.Text = "повтор при восстановлении связи"));
        Assert.Equal("duplicate_id", retry.ErrorCode);
    }

    // ── Вспомогательное ──

    private async Task<Guid> CreateAsync(Guid userId, string type, double x = 0, double y = 0, bool visible = false, CanvasObjectData? data = null)
    {
        var access = await _canvas.GetAccessAsync(_campaignId, userId);
        Assert.NotNull(access);

        var result = await _canvas.CreateObjectAsync(_campaignId, userId, access!, Guid.NewGuid(),
            type, x, y, type == "connection" ? 0 : 200, type == "connection" ? 0 : 120, 1, data ?? Data());
        Assert.True(result.Succeeded, $"create {type} failed: {result.ErrorCode}");

        if (visible)
        {
            await _canvas.UpdateObjectAsync(_campaignId, userId, access!, result.Object!.Id,
                new CanvasUpdateRequest(null, null, null, null, null, null, VisibleToPlayers: true, null));
        }

        return result.Object!.Id;
    }

    private async Task EnablePlayerCanvasEditsAsync()
    {
        var campaign = await _db.Context.Campaigns.FirstAsync(c => c.Id == _campaignId);
        campaign.Options.AllowPlayerCanvasEdits = true;
        await _db.Context.SaveChangesAsync();
    }

    private sealed class InMemoryCanvasFileStore : ICanvasFileStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Task<string> SaveImageAsync(Guid fileId, byte[] content, string contentType, CancellationToken ct = default)
        {
            var path = $"uploads/canvas/{fileId}.png";
            Files[path] = content;
            return Task.FromResult(path);
        }

        public CanvasImageFile? Open(string relativePath) =>
            Files.TryGetValue(relativePath, out var content)
                ? new CanvasImageFile(new MemoryStream(content), "image/png", content.Length)
                : null;

        public void Delete(string relativePath) => Files.Remove(relativePath);
    }

    private sealed class RecordingBroadcaster : IRealtimeBroadcaster
    {
        public List<(Guid CampaignId, CanvasChangeKind Kind, IReadOnlyList<Guid> Ids)> CanvasChanges { get; } = [];

        public Task ActorChangedAsync(Guid campaignId, Guid actorId, ActorChangeKind kind, CancellationToken ct = default) => Task.CompletedTask;

        public Task CampaignChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task RollsChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task SuggestionsChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task CanvasObjectsChangedAsync(Guid campaignId, CanvasChangeKind kind, IReadOnlyList<Guid> objectIds, CancellationToken ct = default)
        {
            CanvasChanges.Add((campaignId, kind, objectIds));
            return Task.CompletedTask;
        }
    }

    public void Dispose() => _db.Dispose();
}
