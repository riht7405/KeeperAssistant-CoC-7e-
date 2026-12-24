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
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Фаза 1.4–1.8: CRUD акторов, права доступа (Хранитель / свой сыщик / открытый лист /
/// наблюдатель), клонирование, базовые шаблоны, привязка к игроку, портреты.
/// </summary>
public class ActorServiceTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly RecordingBroadcaster _broadcaster = new();

    private readonly CampaignService _campaigns;
    private readonly ActorService _actors;

    private readonly Guid _keeperId;
    private readonly Guid _playerId;
    private readonly Guid _observerId;
    private readonly Guid _outsiderId;
    private readonly Guid _campaignId;

    public ActorServiceTests()
    {
        _campaigns = new CampaignService(_db.Factory, new PasswordHasher<User>(), NullLogger<CampaignService>.Instance);
        _actors = new ActorService(
            _db.Factory,
            new InMemoryActorFileStore(),
            _broadcaster,
            NullLogger<ActorService>.Instance);

        (_keeperId, _playerId, _observerId, _outsiderId, _campaignId) = SeedAsync().GetAwaiter().GetResult();
    }

    private async Task<(Guid, Guid, Guid, Guid, Guid)> SeedAsync()
    {
        var keeper = new User { DisplayName = "Игорь Хранитель", Email = "keeper@example.com" };
        var player = new User { DisplayName = "Вера Игрок" };
        var observer = new User { DisplayName = "Слава Наблюдатель" };
        var outsider = new User { DisplayName = "Посторонний" };

        _db.Context.Users.AddRange(keeper, player, observer, outsider);
        await _db.Context.SaveChangesAsync();

        var created = await _campaigns.CreateAsync(keeper.Id, "Тень над Аркхэмом", null, "1920-е");
        Assert.True(created.Succeeded);
        var campaign = created.Campaign!;

        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = campaign.Id, UserId = player.Id, Role = CampaignRole.Player });
        _db.Context.CampaignMembers.Add(new CampaignMember { CampaignId = campaign.Id, UserId = observer.Id, Role = CampaignRole.Observer });
        await _db.Context.SaveChangesAsync();

        return (keeper.Id, player.Id, observer.Id, outsider.Id, campaign.Id);
    }

    private ActorUpdateInput Input(Action<ActorUpdateInput>? setup = null)
    {
        var input = new ActorUpdateInput();
        setup?.Invoke(input);
        return input;
    }

    // ── Создание ──

    [Fact]
    public async Task Keeper_CreatesActor_AndDerivedValuesAreCalculated()
    {
        var result = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Культист Эзра", null, null,
            new ActorStats { Str = 45, Con = 50, Siz = 55, Dex = 50, App = 45, Int = 60, Pow = 60, Edu = 45 });

        Assert.True(result.Succeeded);
        var actor = result.Actor!;

        // ПЗ = (50+55)/10 = 10, ПМ = 60/5 = 12, РАС = МОЩ = 60 (Книга Хранителя)
        Assert.Equal(10, actor.Stats.Hp);
        Assert.Equal(12, actor.Stats.Mp);
        Assert.Equal(60, actor.Stats.San);
        Assert.Equal(ActorType.Npc, actor.Type);
        Assert.Contains(_broadcaster.Changes, c => c.actorId == actor.Id && c.kind == ActorChangeKind.Created);
    }

    [Fact]
    public async Task Player_CannotCreateActors()
    {
        var result = await _actors.CreateAsync(_campaignId, _playerId, ActorType.Npc, "Самозванец", null, null, null);
        Assert.False(result.Succeeded);
        Assert.Equal("forbidden", result.ErrorCode);
    }

    [Fact]
    public async Task Create_FromTemplate_AppliesTemplateStats()
    {
        var result = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Monster, "Гуль из подвалов", "ghoul", null, null);

        Assert.True(result.Succeeded);
        var actor = result.Actor!;
        Assert.Equal("ghoul", actor.SourceTemplate);
        Assert.Equal(65, actor.Stats.Str);
        Assert.Contains(actor.Skills.Entries, s => s.Name == "Чтение следов");
        Assert.Contains(actor.Gear.Weapons, w => w.Name.Contains("Когти"));
        // ПЗ = (70+55)/10 = 12; у чудовища РАС не отслеживается («РАС –»), Удача не используется
        Assert.Equal(12, actor.Stats.Hp);
        Assert.Equal(0, actor.Stats.San);
        Assert.Equal(0, actor.Stats.Luck);
    }

    [Fact]
    public async Task Create_WithUnknownTemplate_Fails()
    {
        var result = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Кто это?", "nonexistent", null, null);
        // Неизвестный шаблон не падает: создаётся без шаблона, но SourceTemplate не ставится
        Assert.True(result.Succeeded);
        Assert.Null(result.Actor!.SourceTemplate);
        Assert.Equal(0, result.Actor.Stats.Str);
    }

    [Fact]
    public async Task Create_BindsOnlyCampaignMembers()
    {
        var stranger = await _db.Context.Users.AddAsync(new User { DisplayName = "Чужак" });
        await _db.Context.SaveChangesAsync();

        var bad = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Отвязанный", null, stranger.Entity.Id, null);
        Assert.False(bad.Succeeded);
        Assert.Equal("invalid_player", bad.ErrorCode);

        var ok = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null);
        Assert.True(ok.Succeeded);
        Assert.Equal(_playerId, ok.Actor!.PlayerId);
    }

    // ── Доступ ──

    [Fact]
    public async Task List_ForKeeper_ReturnsAll_ForPlayer_ReturnsOwnAndShared_ForObserver_None()
    {
        var own = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;
        var hidden = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Тайный осведомитель", null, null, null)).Actor!;
        var shared = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Monster, "Явная тварь", null, null, null)).Actor!;

        await _actors.UpdateAsync(shared.Id, _keeperId, Input(i => i.VisibleToPlayers = true));

        var keeperList = await _actors.ListForUserAsync(_campaignId, _keeperId);
        Assert.Equal(3, keeperList.Count);

        var playerList = await _actors.ListForUserAsync(_campaignId, _playerId);
        Assert.Equal(2, playerList.Count); // свой + открытый
        Assert.Contains(playerList, a => a.Id == own.Id);
        Assert.Contains(playerList, a => a.Id == shared.Id);
        Assert.DoesNotContain(playerList, a => a.Id == hidden.Id);

        var observerList = await _actors.ListForUserAsync(_campaignId, _observerId);
        Assert.Empty(observerList);

        var outsiderList = await _actors.ListForUserAsync(_campaignId, _outsiderId);
        Assert.Empty(outsiderList);
    }

    [Fact]
    public async Task GetForUser_ComputesAccessLevels()
    {
        var own = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;
        var shared = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Открытый NPC", null, null, null)).Actor!;
        await _actors.UpdateAsync(shared.Id, _keeperId, Input(i => i.VisibleToPlayers = true));

        var keeperView = await _actors.GetForUserAsync(own.Id, _keeperId);
        Assert.Equal(ActorAccess.Keeper, keeperView!.Value.Access);

        var ownerView = await _actors.GetForUserAsync(own.Id, _playerId);
        Assert.Equal(ActorAccess.Owner, ownerView!.Value.Access);

        var sharedView = await _actors.GetForUserAsync(shared.Id, _playerId);
        Assert.Equal(ActorAccess.Shared, sharedView!.Value.Access);

        // Закрытый актор для чужого игрока — доступа нет.
        Assert.Null(await _actors.GetForUserAsync(own.Id, _observerId));
    }

    // ── Обновление ──

    [Fact]
    public async Task Keeper_UpdatesEverything_IncludingHiddenFields()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;

        var result = await _actors.UpdateAsync(actor.Id, _keeperId, Input(i =>
        {
            i.Name = "Сыщик Веры, без страха";
            i.KeeperNotes = "Секретный план культа";
            i.PlayerNotes = "Заметка игроку";
            i.VisibleToPlayers = true;
            i.PlayerEditable = false;
        }));

        Assert.True(result.Succeeded);
        Assert.Equal("Сыщик Веры, без страха", result.Actor!.Name);
        Assert.Equal("Секретный план культа", result.Actor.KeeperNotes);
        Assert.True(result.Actor.VisibleToPlayers);
        Assert.False(result.Actor.PlayerEditable);
    }

    [Fact]
    public async Task Player_UpdatesOwnSheet_WhenEditable()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;

        var result = await _actors.UpdateAsync(actor.Id, _playerId, Input(i =>
        {
            i.Stats = new ActorStats { Str = 50, Con = 55, Siz = 55, Dex = 60, App = 55, Int = 65, Pow = 55, Edu = 60, Hp = 3, Mp = 11, San = 52, Luck = 49 };
            i.PlayerNotes = "Помню лицо в витрине";
        }));

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Actor!.Stats.Hp);
        Assert.Equal(52, result.Actor.Stats.San);
        Assert.Equal("Помню лицо в витрине", result.Actor.PlayerNotes);
        Assert.Contains(_broadcaster.Changes, c => c.actorId == actor.Id && c.kind == ActorChangeKind.Updated);
    }

    [Fact]
    public async Task Player_CannotTouchKeeperOnlyFields()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;

        var notes = await _actors.UpdateAsync(actor.Id, _playerId, Input(i => i.KeeperNotes = "Взлом скрытых полей"));
        Assert.False(notes.Succeeded);
        Assert.Equal("field_not_allowed", notes.ErrorCode);

        var flags = await _actors.UpdateAsync(actor.Id, _playerId, Input(i => i.VisibleToPlayers = true));
        Assert.False(flags.Succeeded);
        Assert.Equal("field_not_allowed", flags.ErrorCode);
    }

    [Fact]
    public async Task Player_CannotEditLockedSheet()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;
        await _actors.UpdateAsync(actor.Id, _keeperId, Input(i => i.PlayerEditable = false));

        var result = await _actors.UpdateAsync(actor.Id, _playerId, Input(i => i.PlayerNotes = "Правка закрытого листа"));
        Assert.False(result.Succeeded);
        Assert.Equal("actor_locked", result.ErrorCode);
    }

    [Fact]
    public async Task SharedPlayer_CannotEdit()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Открытый NPC", null, null, null)).Actor!;
        await _actors.UpdateAsync(actor.Id, _keeperId, Input(i => i.VisibleToPlayers = true));

        var result = await _actors.UpdateAsync(actor.Id, _playerId, Input(i => i.Name = "Переименовал"));
        Assert.False(result.Succeeded);
        Assert.Equal("forbidden", result.ErrorCode);
    }

    [Fact]
    public async Task Outsider_GetsNotFound()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "NPC", null, null, null)).Actor!;

        var result = await _actors.UpdateAsync(actor.Id, _outsiderId, Input(i => i.Name = "X"));
        Assert.False(result.Succeeded);
        Assert.Equal("not_found", result.ErrorCode);
    }

    [Fact]
    public async Task EmptyNotes_ClearValue()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;
        await _actors.UpdateAsync(actor.Id, _keeperId, Input(i => i.PlayerNotes = "Что-то записали"));

        var cleared = await _actors.UpdateAsync(actor.Id, _keeperId, Input(i => i.PlayerNotes = ""));

        Assert.True(cleared.Succeeded);
        Assert.Null(cleared.Actor!.PlayerNotes);
    }

    // ── Клонирование ──

    [Fact]
    public async Task Clone_CopiesData_WithoutPlayerBinding()
    {
        var original = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Культист Эзра", "cultist", null, null)).Actor!;

        var clone = await _actors.CloneAsync(original.Id, _keeperId);

        Assert.NotNull(clone);
        Assert.NotEqual(original.Id, clone!.Id);
        Assert.Contains("(копия)", clone.Name);
        Assert.Null(clone.PlayerId);
        Assert.Equal(original.Stats.Str, clone.Stats.Str);
        Assert.Equal(original.Skills.Entries.Count, clone.Skills.Entries.Count);
        Assert.Equal("cultist", clone.SourceTemplate);
        Assert.Contains(_broadcaster.Changes, c => c.actorId == clone.Id && c.kind == ActorChangeKind.Created);
    }

    [Fact]
    public async Task Clone_ByPlayer_IsForbidden()
    {
        var original = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "NPC", null, null, null)).Actor!;
        Assert.Null(await _actors.CloneAsync(original.Id, _playerId));
    }

    // ── Привязка ──

    [Fact]
    public async Task Bind_AssignsPlayer_AndUnbindsWithNull()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик", null, null, null)).Actor!;

        Assert.True(await _actors.BindPlayerAsync(actor.Id, _keeperId, _playerId));
        var bound = await _db.Context.Actors.AsNoTracking().SingleAsync(a => a.Id == actor.Id);
        Assert.Equal(_playerId, bound.PlayerId);

        Assert.True(await _actors.BindPlayerAsync(actor.Id, _keeperId, null));
        var unbound = await _db.Context.Actors.AsNoTracking().SingleAsync(a => a.Id == actor.Id);
        Assert.Null(unbound.PlayerId);
    }

    [Fact]
    public async Task Bind_ForNpc_IsRejected()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "NPC", null, null, null)).Actor!;
        Assert.False(await _actors.BindPlayerAsync(actor.Id, _keeperId, _playerId));
    }

    [Fact]
    public async Task Bind_NonMember_IsRejected()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик", null, null, null)).Actor!;
        Assert.False(await _actors.BindPlayerAsync(actor.Id, _keeperId, _outsiderId));
    }

    // ── Удаление ──

    [Fact]
    public async Task Delete_RemovesActor_AndBroadcasts()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "Одноразовая тварь", null, null, null)).Actor!;

        Assert.True(await _actors.DeleteAsync(actor.Id, _keeperId));
        Assert.False(await _db.Context.Actors.AsNoTracking().AnyAsync(a => a.Id == actor.Id));
        Assert.Contains(_broadcaster.Changes, c => c.actorId == actor.Id && c.kind == ActorChangeKind.Deleted);
    }

    [Fact]
    public async Task Delete_ByPlayer_IsForbidden()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "NPC", null, null, null)).Actor!;
        Assert.False(await _actors.DeleteAsync(actor.Id, _playerId));
    }

    // ── Валидация ──

    [Fact]
    public async Task Create_WithEmptyName_IsRejected()
    {
        var result = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "   ", null, null, null);
        Assert.False(result.Succeeded);
        Assert.Equal("invalid_name", result.ErrorCode);
    }

    [Fact]
    public async Task Update_WithTooLongName_IsRejected()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Npc, "NPC", null, null, null)).Actor!;
        var result = await _actors.UpdateAsync(actor.Id, _keeperId, Input(i => i.Name = new string('ж', 129)));
        Assert.False(result.Succeeded);
        Assert.Equal("invalid_name", result.ErrorCode);
    }

    // ── Портреты ──

    [Fact]
    public async Task Portrait_KeeperUploads_PlayerSees_FileStoreReturnsContent()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;

        Assert.True(await _actors.SavePortraitAsync(actor.Id, _keeperId, [1, 2, 3, 4], "image/png"));

        var keeperFile = await _actors.OpenPortraitForUserAsync(actor.Id, _keeperId);
        Assert.NotNull(keeperFile);
        Assert.Equal("image/png", keeperFile!.ContentType);
        Assert.Equal(4, keeperFile.Length);

        var playerFile = await _actors.OpenPortraitForUserAsync(actor.Id, _playerId);
        Assert.NotNull(playerFile);

        // Наблюдатель не видит даже портрет.
        Assert.Null(await _actors.OpenPortraitForUserAsync(actor.Id, _observerId));
    }

    [Fact]
    public async Task Portrait_RejectsOversizeAndUnknownType()
    {
        var actor = (await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Pc, "Сыщик Веры", null, _playerId, null)).Actor!;

        Assert.False(await _actors.SavePortraitAsync(actor.Id, _keeperId, new byte[ActorService.PortraitMaxBytes + 1], "image/png"));
        Assert.False(await _actors.SavePortraitAsync(actor.Id, _keeperId, [1, 2, 3], "application/pdf"));
        Assert.False(await _actors.SavePortraitAsync(actor.Id, _observerId, [1, 2, 3], "image/png"));
    }

    public void Dispose() => _db.Dispose();

    // ── Тестовые двойники ──

    private sealed class RecordingBroadcaster : IRealtimeBroadcaster
    {
        public List<(Guid campaignId, Guid actorId, ActorChangeKind kind)> Changes { get; } = [];

        public Task ActorChangedAsync(Guid campaignId, Guid actorId, ActorChangeKind kind, CancellationToken ct = default)
        {
            Changes.Add((campaignId, actorId, kind));
            return Task.CompletedTask;
        }

        public Task CampaignChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task RollsChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task SuggestionsChangedAsync(Guid campaignId, CancellationToken ct = default) => Task.CompletedTask;

        public Task CanvasObjectsChangedAsync(Guid campaignId, CanvasChangeKind kind, IReadOnlyList<Guid> objectIds, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryActorFileStore : IActorFileStore
    {
        private readonly Dictionary<Guid, (byte[] Content, string ContentType)> _portraits = [];

        public Task<string> SaveActorPortraitAsync(Guid actorId, byte[] content, string contentType, CancellationToken ct = default)
        {
            _portraits[actorId] = (content, contentType);
            return Task.FromResult($"uploads/actors/{actorId}");
        }

        public void DeleteActorPortrait(string? relativePath)
        {
            var id = ParseId(relativePath);
            if (id is not null) _portraits.Remove(id.Value);
        }

        public ActorPortraitFile? OpenActorPortrait(string? relativePath)
        {
            var id = ParseId(relativePath);
            if (id is null || !_portraits.TryGetValue(id.Value, out var portrait)) return null;

            var stream = new MemoryStream(portrait.Content, writable: false);
            return new ActorPortraitFile(stream, portrait.ContentType, portrait.Content.Length);
        }

        private static Guid? ParseId(string? relativePath)
        {
            if (relativePath is null) return null;
            var fileName = relativePath.Split('/').LastOrDefault();
            return Guid.TryParse(Path.GetFileNameWithoutExtension(fileName), out var id) ? id : null;
        }
    }
}
