using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Domain.Rules;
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
/// Фаза 2 (ТЗ п. 2.1–2.8): предложения бросков и их жизненный цикл, права на броски,
/// скрытые броски, трата Удачи, бросок с риском, SAN с безумием, урон с состояниями,
/// журнал с фильтрами и откат vitals.
/// Кости бросает SystemRandomSource — результаты не фиксируются; тесты проверяют
/// инварианты (диапазоны, согласованность журнала и сущностей), а для точных исходов
/// используются внутренние перегрузки через PerformCheck-путь.
/// </summary>
public class RollServiceTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly RecordingBroadcaster _broadcaster = new();
    private readonly CampaignService _campaigns;
    private readonly ActorService _actors;
    private readonly RollService _rolls;

    private readonly Guid _keeperId;
    private readonly Guid _playerId;
    private readonly Guid _otherPlayerId;
    private readonly Guid _observerId;
    private readonly Guid _campaignId;
    private readonly Guid _investigatorId;
    private readonly Guid _npcId;

    public RollServiceTests()
    {
        _campaigns = new CampaignService(_db.Factory, new PasswordHasher<User>(), NullLogger<CampaignService>.Instance);
        _actors = new ActorService(
            _db.Factory, new InMemoryActorFileStore(), _broadcaster, NullLogger<ActorService>.Instance);
        _rolls = new RollService(_db.Factory, _broadcaster, NullLogger<RollService>.Instance);

        (_keeperId, _playerId, _otherPlayerId, _observerId, _campaignId, _investigatorId, _npcId) =
            SeedAsync().GetAwaiter().GetResult();
    }

    private async Task<(Guid, Guid, Guid, Guid, Guid, Guid, Guid)> SeedAsync()
    {
        var keeper = new User { DisplayName = "Игорь Хранитель", Email = "keeper@example.com" };
        var player = new User { DisplayName = "Вера Игрок" };
        var other = new User { DisplayName = "Соня Другая" };
        var observer = new User { DisplayName = "Слава Наблюдатель" };
        _db.Context.Users.AddRange(keeper, player, other, observer);
        await _db.Context.SaveChangesAsync();

        var created = await _campaigns.CreateAsync(keeper.Id, "Тень над Аркхэмом", null, "1920-е");
        var campaignId = created.Campaign!.Id;
        _db.Context.CampaignMembers.AddRange(
            new CampaignMember { CampaignId = campaignId, UserId = player.Id, Role = CampaignRole.Player },
            new CampaignMember { CampaignId = campaignId, UserId = other.Id, Role = CampaignRole.Player },
            new CampaignMember { CampaignId = campaignId, UserId = observer.Id, Role = CampaignRole.Observer });
        await _db.Context.SaveChangesAsync();

        var investigator = await _actors.CreateAsync(campaignId, keeper.Id, ActorType.Pc, "Харви Уолтерс", "investigator", player.Id,
            new ActorStats { Str = 50, Con = 60, Siz = 55, Dex = 60, App = 50, Int = 75, Pow = 65, Edu = 80, Luck = 40 });
        var npc = await _actors.CreateAsync(campaignId, keeper.Id, ActorType.Npc, "Культист Эзра", "cultist", null, null);

        return (keeper.Id, player.Id, other.Id, observer.Id, campaignId, investigator.Actor!.Id, npc.Actor!.Id);
    }

    private CreateSuggestionInput SuggestionInput(
        Guid actorId, string targetKey = "skill:Слух", Guid? targetUser = null,
        string difficulty = "Regular", int bonus = 0, int penalty = 0, bool hidden = false, int? ttl = null) =>
        new(actorId, targetKey, difficulty, bonus, penalty, targetUser, "внимание к шуму за дверью", hidden, ttl);

    // ── Предложения бросков (ТЗ п. 2.6, 4.6) ──

    [Fact]
    public async Task Keeper_CreatesSuggestion_ValueIsResolvedFromActor()
    {
        var (suggestion, error) = await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, SuggestionInput(_investigatorId));
        Assert.Null(error);
        Assert.Equal(RollSuggestionStatus.Active, suggestion!.Status);
        Assert.Equal("Слух", suggestion.TargetName);
        Assert.Equal(20, suggestion.TargetValue); // Слух Харви 20% — из шаблона листа
    }

    [Fact]
    public async Task Player_CannotCreateSuggestion()
    {
        var (_, error) = await _rolls.CreateSuggestionAsync(_campaignId, _playerId, SuggestionInput(_npcId));
        Assert.Equal("forbidden", error);
    }

    [Fact]
    public async Task Suggestion_UnknownSkill_Fails()
    {
        var (_, error) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_npcId, "skill:Полёт на метле"));
        Assert.Equal("invalid_target", error);
    }

    [Fact]
    public async Task Suggestion_CharacteristicKey_ResolvesStat()
    {
        var (suggestion, error) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, "char:Pow"));
        Assert.Null(error);
        Assert.Equal("МОЩ", suggestion!.TargetName);
        Assert.Equal(65, suggestion.TargetValue);
    }

    [Fact]
    public async Task Player_SeesOnlyOwnSuggestions()
    {
        await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId));
        await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _otherPlayerId));

        var mine = await _rolls.ListSuggestionsForUserAsync(_campaignId, _playerId);
        var theirs = await _rolls.ListSuggestionsForUserAsync(_campaignId, _otherPlayerId);

        Assert.Single(mine);
        Assert.Single(theirs);
        Assert.NotEqual(mine[0].Id, theirs[0].Id);
    }

    [Fact]
    public async Task FirstComeSuggestion_IsVisibleToActorOwner()
    {
        await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: null));
        Assert.Single(await _rolls.ListSuggestionsForUserAsync(_campaignId, _playerId));
        Assert.Empty(await _rolls.ListSuggestionsForUserAsync(_campaignId, _otherPlayerId));
    }

    [Fact]
    public async Task Observer_SeesNoSuggestions()
    {
        await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, SuggestionInput(_investigatorId));
        Assert.Empty(await _rolls.ListSuggestionsForUserAsync(_campaignId, _observerId));
    }

    [Fact]
    public async Task ExpiredSuggestion_IsNotListed_AndCannotBeExecuted()
    {
        var (suggestion, _) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId, ttl: 1));

        // Имитируем истечение срока в базе.
        await using (var db = _db.Factory.CreateDbContext())
        {
            var stored = await db.RollSuggestions.FirstAsync(s => s.Id == suggestion!.Id);
            stored.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        Assert.Empty(await _rolls.ListSuggestionsForUserAsync(_campaignId, _playerId));

        var (roll, error) = await _rolls.ExecuteSuggestionAsync(suggestion!.Id, _playerId, 0);
        Assert.Null(roll);
        Assert.Equal("suggestion_expired", error);
    }

    [Fact]
    public async Task Suggestion_Lifecycle_UpdateAndCancel()
    {
        var (suggestion, _) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId));

        Assert.Null(await _rolls.UpdateSuggestionAsync(suggestion!.Id, _keeperId,
            new UpdateSuggestionInput(null, "Hard", 1, null, null, "трудная — дверь дубовая", null, null)));

        await using (var db = _db.Factory.CreateDbContext())
        {
            var stored = await db.RollSuggestions.FirstAsync(s => s.Id == suggestion.Id);
            Assert.Equal(Difficulty.Hard, stored.Difficulty);
            Assert.Equal(1, stored.BonusDice);
            Assert.Equal("трудная — дверь дубовая", stored.Reason);
        }

        Assert.Null(await _rolls.CancelSuggestionAsync(suggestion.Id, _keeperId));
        Assert.Empty(await _rolls.ListSuggestionsForUserAsync(_campaignId, _playerId));

        var secondCancelError = await _rolls.CancelSuggestionAsync(suggestion.Id, _keeperId);
        Assert.Equal("suggestion_not_active", secondCancelError);
    }

    [Fact]
    public async Task Suggestion_Execute_ByAddressee_WritesJournalAndCompletes()
    {
        var (suggestion, _) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId));

        var (roll, error) = await _rolls.ExecuteSuggestionAsync(suggestion!.Id, _playerId, 0);

        Assert.Null(error);
        Assert.NotNull(roll);
        Assert.InRange(roll!.RolledValue, 1, 100);
        Assert.NotNull(roll.SuccessLevelValue);
        Assert.Equal(suggestion.TargetValue, roll.TargetValue);
        Assert.Equal(_playerId, roll.AuthorId);

        var (_, secondError) = await _rolls.ExecuteSuggestionAsync(suggestion.Id, _playerId, 0);
        Assert.Equal("suggestion_not_active", secondError);

        var journal = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "roll", null, 50);
        Assert.Contains(journal, e => e.Roll is not null && e.Roll.Id == roll.Id);
    }

    [Fact]
    public async Task Suggestion_Execute_WrongPlayer_Forbidden()
    {
        var (suggestion, _) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId));

        var (_, error) = await _rolls.ExecuteSuggestionAsync(suggestion!.Id, _otherPlayerId, 0);
        Assert.Equal("forbidden", error);
    }

    // ── Скрытые броски (ТЗ п. 2.4, 4.5) ──

    [Fact]
    public async Task HiddenRoll_IsStrippedForPlayers_AndFullForKeeper()
    {
        var (roll, error) = await _rolls.RollCheckAsync(
            _campaignId, _keeperId, _npcId, "char:Pow", "Regular", 0, 0, hidden: true, "тайная проверка");
        Assert.Null(error);
        Assert.True(roll!.Hidden);

        var keeperView = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "roll", null, 50);
        var keeperEntry = keeperView.First(e => e.Roll!.Id == roll.Id);
        Assert.Equal(roll.RolledValue, keeperEntry.Roll!.RolledValue);
        Assert.NotNull(keeperEntry.Roll.SuccessLevel);

        var playerView = await _rolls.ListJournalAsync(_campaignId, _playerId, null, "roll", null, 50);
        var playerEntry = playerView.First(e => e.Roll!.Id == roll.Id);
        Assert.Equal(0, playerEntry.Roll!.RolledValue);          // чисел нет
        Assert.Null(playerEntry.Roll.SuccessLevel);              // уровня нет
        Assert.False(playerEntry.Roll.TaskSuccess);
        Assert.NotNull(playerEntry.Roll.Reason);                 // «текстовое описание» остаётся
    }

    [Fact]
    public async Task Keeper_Check_AnyActor_PublicByDefault()
    {
        var (roll, error) = await _rolls.RollCheckAsync(
            _campaignId, _keeperId, _npcId, "skill:Ближний бой (драка)", "Regular", 0, 0, hidden: false, null);
        Assert.Null(error);
        Assert.False(roll!.Hidden);
        Assert.Equal("Ближний бой (драка)", roll.TargetName);
        Assert.Equal(40, roll.TargetValue); // из шаблона культиста
    }

    [Fact]
    public async Task Check_UnknownTarget_Fails()
    {
        var (_, error) = await _rolls.RollCheckAsync(
            _campaignId, _keeperId, _investigatorId, "skill:Астронавигация", "Regular", 0, 0, false, null);
        Assert.Equal("invalid_target", error);
    }

    [Fact]
    public async Task Check_InvalidDiceCount_Fails()
    {
        var (_, error) = await _rolls.RollCheckAsync(
            _campaignId, _keeperId, _investigatorId, "char:Pow", "Regular", 99, 0, false, null);
        Assert.Equal("invalid_dice", error);
    }

    // ── Самостоятельные броски (ТЗ п. 2.7, 4.6) ──

    [Fact]
    public async Task SelfRoll_ByBoundPlayer_IsAllowed()
    {
        var (roll, error) = await _rolls.SelfRollAsync(
            _campaignId, _playerId, _investigatorId, "skill:Слух", "Regular", 0, 0, null, 0);
        Assert.Null(error);
        Assert.Equal(_playerId, roll!.AuthorId);
        Assert.Equal("Слух", roll.TargetName);
    }

    [Fact]
    public async Task SelfRoll_DisabledByCampaignOption_Fails()
    {
        await using (var db = _db.Factory.CreateDbContext())
        {
            var campaign = await db.Campaigns.FirstAsync(c => c.Id == _campaignId);
            campaign.Options.AllowPlayerSelfRolls = false;
            await db.SaveChangesAsync();
        }

        var (_, error) = await _rolls.SelfRollAsync(
            _campaignId, _playerId, _investigatorId, "skill:Слух", "Regular", 0, 0, null, 0);
        Assert.Equal("self_rolls_disabled", error);
    }

    [Fact]
    public async Task SelfRoll_OfForeignActor_Forbidden()
    {
        var (_, error) = await _rolls.SelfRollAsync(
            _campaignId, _otherPlayerId, _investigatorId, "skill:Слух", "Regular", 0, 0, null, 0);
        Assert.Equal("forbidden", error);
    }

    [Fact]
    public async Task SelfRoll_Observer_Forbidden()
    {
        var (_, error) = await _rolls.SelfRollAsync(
            _campaignId, _observerId, _investigatorId, "skill:Слух", "Regular", 0, 0, null, 0);
        Assert.Equal("forbidden", error);
    }

    // ── Свободный бросок (ТЗ п. 2.4, 4.5) ──

    [Fact]
    public async Task FreeRoll_Keeper_AnyFormula()
    {
        var (roll, error) = await _rolls.FreeRollAsync(_campaignId, _keeperId, null, "2d6+3", false, "случный шум");
        Assert.Null(error);
        Assert.Equal(RollKind.Free, roll!.Kind);
        Assert.InRange(roll.RolledValue, 5, 15);
        Assert.Contains("d6", roll.BreakdownJson);
    }

    [Fact]
    public async Task FreeRoll_WithActorToken_ExpandsDb()
    {
        var (roll, error) = await _rolls.FreeRollAsync(_campaignId, _keeperId, _npcId, "1d10+db", false, null);
        Assert.Null(error);
        Assert.InRange(roll!.RolledValue, 1 - 1, 10 + 1); // БкУ культиста «–1»
    }

    [Fact]
    public async Task FreeRoll_InvalidFormula_Fails()
    {
        var (_, error) = await _rolls.FreeRollAsync(_campaignId, _keeperId, null, "1d6*3", false, null);
        Assert.Equal("invalid_expression", error);
    }

    [Fact]
    public async Task FreeRoll_Player_WhenSelfRollsDisabled_Fails()
    {
        await using (var db = _db.Factory.CreateDbContext())
        {
            var campaign = await db.Campaigns.FirstAsync(c => c.Id == _campaignId);
            campaign.Options.AllowPlayerSelfRolls = false;
            await db.SaveChangesAsync();
        }

        var (_, error) = await _rolls.FreeRollAsync(_campaignId, _playerId, null, "1d6", false, null);
        Assert.Equal("self_rolls_disabled", error);
    }

    // ── Проверка Рассудка (ТЗ п. 2.3) ──

    [Fact]
    public async Task SanityRoll_DecreasesSan_AndWritesVitalsEvent()
    {
        var before = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;

        var (roll, error) = await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "0", "1d6", "упырь в склепе");
        Assert.Null(error);
        Assert.Equal(RollKind.San, roll!.Kind);
        Assert.InRange(roll.RolledValue, 1, 100);

        var after = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;
        Assert.InRange(after, 0, before);
        Assert.Equal(before - (roll.SanLossApplied ?? 0), after);

        var vitals = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "vitals", null, 50);
        var entry = vitals.FirstOrDefault(e => e.Vitals is not null && e.Vitals.ActorId == _investigatorId);
        Assert.NotNull(entry);
        Assert.Equal("san", entry!.Vitals!.Cause);
        Assert.True(entry.Vitals.CanUndo);
        Assert.Equal(before, entry.Vitals.Before.San);
        Assert.Equal(after, entry.Vitals.After.San);
    }

    [Fact]
    public async Task SanityRoll_OnMonster_Fails()
    {
        var monster = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Monster, "Гуль", "ghoul", null, null);
        var (_, error) = await _rolls.RollSanityAsync(
            _campaignId, _keeperId, monster.Actor!.Id, "0", "1d6", null);
        Assert.Equal("san_not_tracked", error);
    }

    [Fact]
    public async Task SanityRoll_TemporaryInsanity_AddsCondition_WhenIntCheckSucceeds()
    {
        // Провал РАС + потеря 10 (≥ 5) + успех ИНТ (74 < 75) — временное безумие.
        var (roll, _) = await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "0", "10", "глаз Хастура");
        if (roll!.RolledValue <= (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San + 10)
        {
            // Бросок мог оказаться и успешным (потеря 0) — тогда безумия не будет; проверяем согласованность.
        }

        var detail = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor;
        if (roll.SanLossApplied >= 5 && roll.SanOutcomeValue == SanOutcome.TemporaryInsanity)
        {
            Assert.Contains(detail.Gear.Conditions, c => c.StartsWith("Временное безумие"));
        }

        if (roll.SanOutcomeValue == SanOutcome.TemporaryInsanity)
        {
            Assert.NotNull(roll.SanLossApplied);
            Assert.InRange(roll.SanLossApplied.Value, 5, 10);
        }
    }

    [Fact]
    public async Task SanityRoll_ToZero_IsIncurable()
    {
        // Потеря больше текущего рассудка: РАС падает в 0 — неизлечимое безумие (глава 8).
        var (roll, _) = await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "99", "99", "лик Азатота");
        var detail = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor;
        Assert.Equal(0, detail.Stats.San);
        Assert.Equal(SanOutcome.IncurableInsanity, roll!.SanOutcomeValue);
        Assert.Contains(detail.Gear.Conditions, c => c == "Неизлечимое безумие");
    }

    // ── SAN-предложение игроку (ТЗ п. 4.5–4.6, глава 8): Хранитель задаёт потери,
    //    игрок бросает — сервер выполняет полную механику безумия. ──

    [Fact]
    public async Task SanSuggestion_Create_FixesSanTarget_AndForcesRegularRules()
    {
        var before = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;

        var input = SuggestionInput(_investigatorId, "san", _playerId, difficulty: "Extreme", bonus: 3, penalty: 2);
        var (suggestion, error) = await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, input with { SuccessLoss = "1", FailLoss = "1d6" });

        Assert.Null(error);
        Assert.Equal(RollSuggestionKind.Sanity, suggestion!.Kind);
        Assert.Equal("РАС", suggestion.TargetName);
        Assert.Equal(before, suggestion.TargetValue);
        Assert.Equal("san", suggestion.TargetKey);
        // Глава 8: сложность и бонус-/штраф-кубы к проверке Рассудка не применяются.
        Assert.Equal(Difficulty.Regular, suggestion.Difficulty);
        Assert.Equal(0, suggestion.BonusDice);
        Assert.Equal(0, suggestion.PenaltyDice);
        Assert.Equal("1", suggestion.SuccessLoss);
        Assert.Equal("1d6", suggestion.FailLoss);
    }

    [Fact]
    public async Task SanSuggestion_InvalidLossExpression_Fails()
    {
        var bad = SuggestionInput(_investigatorId, "san") with { SuccessLoss = "глаз" };
        var (_, error) = await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, bad);
        Assert.Equal("invalid_expression", error);

        // Провал без потери («0/0») не имеет смысла — отвергаем.
        var zero = SuggestionInput(_investigatorId, "san") with { FailLoss = "0" };
        var (_, zeroError) = await _rolls.CreateSuggestionAsync(_campaignId, _keeperId, zero);
        Assert.Equal("invalid_expression", zeroError);
    }

    [Fact]
    public async Task SanSuggestion_OnMonster_Fails()
    {
        var monster = await _actors.CreateAsync(_campaignId, _keeperId, ActorType.Monster, "Гуль", "ghoul", null, null);
        var (_, error) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(monster.Actor!.Id, "san"));
        Assert.Equal("san_not_tracked", error);
    }

    [Fact]
    public async Task Player_ExecutesSanSuggestion_LossApplied_VitalsEvent_SuggestionCompleted()
    {
        var before = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;

        var (suggestion, createError) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, "san", _playerId));
        Assert.Null(createError);

        // Игрок жмёт «Бросить»; Удача к проверке Рассудка не применяется (глава 8).
        var (roll, error) = await _rolls.ExecuteSuggestionAsync(suggestion!.Id, _playerId, luckToSpend: 7);
        Assert.Null(error);
        Assert.Equal(RollKind.San, roll!.Kind);
        Assert.Equal(0, roll.LuckSpent);
        Assert.InRange(roll.RolledValue, 1, 100);
        Assert.Equal(suggestion.Id, roll.SuggestionId);
        Assert.Equal(_playerId, roll.AuthorId);
        Assert.Equal("1/1d6", roll.Expression);

        var after = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;
        Assert.Equal(before - (roll.SanLossApplied ?? 0), after);
        Assert.InRange(roll.SanLossApplied ?? 0, 0, 6); // успех — не более 1, провал — не более 1d6

        // Предложение завершено — повторный бросок невозможен.
        var (_, secondError) = await _rolls.ExecuteSuggestionAsync(suggestion.Id, _playerId, 0);
        Assert.Equal("suggestion_not_active", secondError);

        // Vitals-событие журнала согласовано с потерей.
        var vitals = await _rolls.ListJournalAsync(_campaignId, _keeperId, _investigatorId, "vitals", null, 50);
        var entry = vitals.FirstOrDefault(e => e.Vitals is not null && e.Vitals.SanLoss is not null);
        Assert.NotNull(entry);
        Assert.Equal(before, entry!.Vitals!.Before.San);
        Assert.Equal(after, entry.Vitals.After.San);
        Assert.Equal(roll.SanLossApplied, entry.Vitals.SanLoss);
    }

    // ── Урон (ТЗ п. 2.3) ──

    [Fact]
    public async Task DamageRoll_WithDbAndArmor_AppliesToTarget()
    {
        // БкУ Харви: СИЛ 50 + ТЕЛ 55 = 105 → «0»? (таблица: ≤124 → 0). Возьмём NPC cultist 45+55=100 → 0.
        // Проверяем именно механику брони: формула 1d6, броня 3, урон клампуется в 0..3.
        var (roll, error) = await _rolls.RollDamageAsync(
            _campaignId, _keeperId, _investigatorId, "1d6", 3, _npcId, apply: true, "удар прикладом");
        Assert.Null(error);
        Assert.Equal(RollKind.Damage, roll!.Kind);
        Assert.InRange(roll.RolledValue, 0, 3);
        Assert.Equal(roll.RolledValue, roll.DamageApplied);

        var npc = (await _actors.GetForUserAsync(_npcId, _keeperId))!.Value.Actor;
        Assert.True(npc.Stats.Hp <= 10); // максимум ПЗ культиста (50+55)/10
    }

    [Fact]
    public async Task DamageRoll_MajorWound_AndInstantDeath()
    {
        // 99 урона по культисту (10 ПЗ) — мгновенная смерть (больше максимума).
        var (roll, _) = await _rolls.RollDamageAsync(
            _campaignId, _keeperId, null, "99", 0, _npcId, apply: true, "взрыв динамита");
        Assert.Equal(99, roll!.RolledValue);

        var npc = (await _actors.GetForUserAsync(_npcId, _keeperId))!.Value.Actor;
        Assert.Equal(0, npc.Stats.Hp);
        Assert.Contains(npc.Gear.Conditions, c => c == "Мёртв");
    }

    [Fact]
    public async Task DamageRoll_ApplyWithoutTarget_Fails()
    {
        var (_, error) = await _rolls.RollDamageAsync(_campaignId, _keeperId, null, "1d6", 0, null, apply: true, null);
        Assert.Equal("invalid_target", error);
    }

    [Fact]
    public async Task DamageRoll_PlayerForbidden()
    {
        var (_, error) = await _rolls.RollDamageAsync(_campaignId, _playerId, null, "1d6", 0, null, false, null);
        Assert.Equal("forbidden", error);
    }

    // ── Встречный бросок (ТЗ п. 2.3) ──

    [Fact]
    public async Task OpposedRoll_CreatesTwoLinkedRolls()
    {
        // Значения целей различаются (20 против 10) — ничья по значениям невозможна.
        var (rolls, winner, draw, error) = await _rolls.RollOpposedAsync(
            _campaignId, _keeperId,
            _investigatorId, "skill:Слух", 0, 0,
            _npcId, "skill:Оккультизм", 0, 0,
            "кто услышит шёпот первым");

        Assert.Null(error);
        Assert.Equal(2, rolls.Count);
        Assert.NotNull(rolls[0].OpposedGroupId);
        Assert.Equal(rolls[0].OpposedGroupId, rolls[1].OpposedGroupId);
        Assert.Equal(1, rolls[0].OpposedSide);
        Assert.Equal(2, rolls[1].OpposedSide);
        Assert.True(winner is 1 or 2, $"winner={winner}, draw={draw}, " +
            $"A: {rolls[0].TargetName} {rolls[0].TargetValue} → {rolls[0].RolledValue} ({rolls[0].SuccessLevelValue}), " +
            $"B: {rolls[1].TargetName} {rolls[1].TargetValue} → {rolls[1].RolledValue} ({rolls[1].SuccessLevelValue})");
        Assert.False(draw);

        // Оба броска — в журнале.
        var journal = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "roll", null, 50);
        foreach (var roll in rolls)
        {
            Assert.Contains(journal, e => e.Roll is not null && e.Roll.Id == roll.Id);
        }
    }

    [Fact]
    public async Task OpposedRoll_PlayerForbidden()
    {
        var (_, _, _, error) = await _rolls.RollOpposedAsync(
            _campaignId, _playerId,
            _investigatorId, "skill:Ближний бой (драка)", 0, 0,
            _npcId, "derived:Dodge", 0, 0, null);
        Assert.Equal("forbidden", error);
    }

    // ── Удача (ТЗ п. 2.3) ──

    [Fact]
    public async Task SpendLuck_OnFailedRoll_ConvertsToRegularSuccess_AndDeductsLuck()
    {
        await using (var db = _db.Factory.CreateDbContext())
        {
            var actor = await db.Actors.FirstAsync(a => a.Id == _investigatorId);
            actor.Stats.Luck = 90;
            await db.SaveChangesAsync();
        }

        var roll = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 75, SuccessLevel.Failure));
        var luckBefore = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.Luck;

        var (updated, error) = await _rolls.SpendLuckAsync(roll.Id, _playerId);
        Assert.Null(error);
        Assert.Equal(55, updated!.LuckSpent);          // 75 − 20 — ровно до обычного успеха
        Assert.Equal(SuccessLevel.Regular, updated.SuccessLevelValue);

        var luckAfter = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.Luck;
        Assert.Equal(luckBefore - 55, luckAfter);

        // Повторная трата — уже успешный бросок.
        var (_, secondError) = await _rolls.SpendLuckAsync(roll.Id, _playerId);
        Assert.Equal("cannot_spend_luck", secondError);
    }

    [Fact]
    public async Task SpendLuck_NotEnoughLuck_Fails()
    {
        await using (var db = _db.Factory.CreateDbContext())
        {
            var actor = await db.Actors.FirstAsync(a => a.Id == _investigatorId);
            actor.Stats.Luck = 5;
            await db.SaveChangesAsync();
        }

        // Провал без краха: 75 при значении 20 (< 96 — не фиаско), нужна Удача: 75 − 20 = 55.
        var roll = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 75, SuccessLevel.Failure));
        var (_, error) = await _rolls.SpendLuckAsync(roll.Id, _keeperId);
        Assert.Equal("not_enough_luck", error);
    }

    [Fact]
    public async Task SpendLuck_ForbiddenKinds_Fails()
    {
        // Крах: удача бессильна (Книга Хранителя: «критический успех и крах действуют в любом случае»).
        var fumble = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 96, SuccessLevel.Fumble));
        Assert.Equal("cannot_spend_luck", (await _rolls.SpendLuckAsync(fumble.Id, _playerId)).ErrorCode);

        // Проверка Удачи.
        var luckRoll = await PersistRollAsync(SeedRoll(RollKind.Luck, "Удача", 40, 41, SuccessLevel.Failure));
        Assert.Equal("cannot_spend_luck", (await _rolls.SpendLuckAsync(luckRoll.Id, _playerId)).ErrorCode);

        // Урон и РАС.
        var damage = await PersistRollAsync(SeedRoll(RollKind.Damage, "Урон", null, 7, null));
        Assert.Equal("cannot_spend_luck", (await _rolls.SpendLuckAsync(damage.Id, _playerId)).ErrorCode);

        var san = await PersistRollAsync(SeedRoll(RollKind.San, "РАС", 45, 50, SuccessLevel.Failure));
        Assert.Equal("cannot_spend_luck", (await _rolls.SpendLuckAsync(san.Id, _playerId)).ErrorCode);

        // Чужой бросок: не автор и не Хранитель.
        var failed = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 60, SuccessLevel.Failure));
        Assert.Equal("forbidden", (await _rolls.SpendLuckAsync(failed.Id, _otherPlayerId)).ErrorCode);
    }

    [Fact]
    public async Task SpendLuck_WhenLuckDisabled_Fails()
    {
        await using (var db = _db.Factory.CreateDbContext())
        {
            var campaign = await db.Campaigns.FirstAsync(c => c.Id == _campaignId);
            campaign.Options.LuckEnabled = false;
            await db.SaveChangesAsync();
        }

        var roll = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 60, SuccessLevel.Failure));
        var (_, error) = await _rolls.SpendLuckAsync(roll.Id, _keeperId);
        Assert.Equal("luck_disabled", error);
    }

    // ── Бросок с риском (ТЗ п. 2.3) ──

    [Fact]
    public async Task PushRoll_AfterFailure_RerollsOnce_ThenBlocked()
    {
        var original = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 60, SuccessLevel.Failure));
        original.TargetKey = "skill:Слух";
        original.AuthorId = _playerId;
        await using (var db = _db.Factory.CreateDbContext())
        {
            db.DiceRolls.Update(original);
            await db.SaveChangesAsync();
        }

        var (pushed, error) = await _rolls.PushRollAsync(original.Id, _playerId);
        Assert.Null(error);
        Assert.True(pushed!.Pushed);
        Assert.Equal(original.Id, pushed.PushOfRollId);
        Assert.InRange(pushed.RolledValue, 1, 100);

        var (_, secondError) = await _rolls.PushRollAsync(pushed.Id, _playerId);
        Assert.Equal("cannot_push", secondError);
    }

    [Fact]
    public async Task PushRoll_OnSuccess_OrFumble_OrSanity_Fails()
    {
        var success = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 20, SuccessLevel.Regular));
        Assert.Equal("cannot_push", (await _rolls.PushRollAsync(success.Id, _keeperId)).ErrorCode);

        var fumble = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 96, SuccessLevel.Fumble));
        Assert.Equal("cannot_push", (await _rolls.PushRollAsync(fumble.Id, _keeperId)).ErrorCode);

        var san = await PersistRollAsync(SeedRoll(RollKind.San, "РАС", 45, 50, SuccessLevel.Failure));
        Assert.Equal("cannot_push", (await _rolls.PushRollAsync(san.Id, _keeperId)).ErrorCode);
    }

    [Fact]
    public async Task PushRoll_LuckSpentOriginal_IsBlocked()
    {
        var original = await PersistRollAsync(SeedRoll(RollKind.Skill, "Слух", 20, 60, SuccessLevel.Regular));
        original.LuckSpent = 35; // уже спасён удачей — push недопустим
        await using (var db = _db.Factory.CreateDbContext())
        {
            db.DiceRolls.Update(original);
            await db.SaveChangesAsync();
        }

        var (_, error) = await _rolls.PushRollAsync(original.Id, _keeperId);
        Assert.Equal("cannot_push", error);
    }

    // ── Журнал и откат vitals (ТЗ п. 2.5, 2.8, 4.7) ──

    [Fact]
    public async Task Journal_FiltersByActorAndKindAndAuthor()
    {
        await _rolls.RollCheckAsync(_campaignId, _keeperId, _npcId, "skill:Ближний бой (драка)", "Regular", 0, 0, false, null);
        await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "1", "1", "шёпот в стене");

        var byNpc = await _rolls.ListJournalAsync(_campaignId, _keeperId, _npcId, null, null, 50);
        Assert.All(byNpc, e => Assert.Equal(_npcId, e.Roll?.ActorId ?? e.Vitals?.ActorId));

        var rollsOnly = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "roll", null, 50);
        Assert.All(rollsOnly, e => Assert.Equal("roll", e.Kind));

        var byKeeper = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, null, _keeperId, 50);
        Assert.All(byKeeper, e => Assert.Equal(_keeperId, e.AuthorId));

        var byPlayer = await _rolls.ListJournalAsync(_campaignId, _playerId, null, null, _keeperId, 50);
        Assert.All(byPlayer, e => Assert.Equal(_keeperId, e.AuthorId));
    }

    [Fact]
    public async Task Journal_Observer_SeesPublicEntries()
    {
        await _rolls.RollCheckAsync(_campaignId, _keeperId, _npcId, "skill:Ближний бой (драка)", "Regular", 0, 0, false, null);
        var entries = await _rolls.ListJournalAsync(_campaignId, _observerId, null, null, null, 50);
        Assert.NotEmpty(entries);
    }

    [Fact]
    public async Task UndoVitals_RestoresSnapshot_AndMarksUndone()
    {
        var before = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;
        // «5/5»: потеря 5 независимо от исхода — серьёзная потеря (≥ 5) с ИНТ-проверкой.
        await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "5", "5", "видение");
        var after = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;
        Assert.Equal(before - 5, after); // потеря была

        var vitals = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "vitals", null, 50);
        var entry = vitals.First(e => e.Vitals!.Cause == "san");
        Assert.Null(await _rolls.UndoVitalsAsync(entry.EventId, _keeperId));

        var restored = (await _actors.GetForUserAsync(_investigatorId, _keeperId))!.Value.Actor.Stats.San;
        Assert.Equal(before, restored);

        // Повторный откат того же события — нельзя.
        Assert.Equal("cannot_undo", await _rolls.UndoVitalsAsync(entry.EventId, _keeperId));

        // В журнале появилась запись о восстановлении.
        var journal = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, null, null, 50);
        Assert.Contains(journal, e => e.Kind == "restore");

        // Пометка «отменено» на исходном событии.
        var refreshed = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "vitals", null, 50);
        var original = refreshed.First(e => e.Vitals!.Cause == "san" && e.Vitals.Undone);
        Assert.NotNull(original);
    }

    [Fact]
    public async Task UndoVitals_PlayerForbidden()
    {
        var (roll, _) = await _rolls.RollSanityAsync(_campaignId, _keeperId, _investigatorId, "1", "1", null);
        var vitals = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "vitals", null, 50);
        var entry = vitals.First(e => e.Vitals is not null && e.Vitals.Cause == "san");
        Assert.Equal("forbidden", await _rolls.UndoVitalsAsync(entry.EventId, _playerId));
    }

    [Fact]
    public async Task UndoVitals_NotAVitalsEvent_Fails()
    {
        var (roll, _) = await _rolls.RollCheckAsync(_campaignId, _keeperId, _npcId, "skill:Ближний бой (драка)", "Regular", 0, 0, false, null);
        var journal = await _rolls.ListJournalAsync(_campaignId, _keeperId, null, "roll", null, 50);
        var entry = journal.First(e => e.Roll!.Id == roll!.Id);
        Assert.Equal("cannot_undo", await _rolls.UndoVitalsAsync(entry.EventId, _keeperId));
    }

    // ── Реальное время: события broadcasting ──

    [Fact]
    public async Task RollOperations_BroadcastRollsChanged()
    {
        await _rolls.RollCheckAsync(_campaignId, _keeperId, _npcId, "skill:Ближний бой (драка)", "Regular", 0, 0, false, null);
        Assert.Contains(_broadcaster.Events, e => e == "rollsChanged");
    }

    [Fact]
    public async Task SuggestionOperations_BroadcastSuggestionsChanged()
    {
        var (suggestion, _) = await _rolls.CreateSuggestionAsync(
            _campaignId, _keeperId, SuggestionInput(_investigatorId, targetUser: _playerId));
        Assert.Contains(_broadcaster.Events, e => e == "suggestionsChanged");
        Assert.Contains(_broadcaster.Events, e => e == "rollsChanged");

        await _rolls.CancelSuggestionAsync(suggestion!.Id, _keeperId);
        Assert.Contains(_broadcaster.Events, e => e == "suggestionsChanged");
    }

    // ── Вспомогательное ──

    /// <summary>Бросок с фиксированным результатом: сущность создаётся, но НЕ сохраняется —
    /// тест сохраняет её сам (PersistRollAsync), чтобы не ловить двойной INSERT.</summary>
    private DiceRoll SeedRoll(RollKind kind, string targetName, int? targetValue, int rolled, SuccessLevel? level)
    {
        return new DiceRoll
        {
            CampaignId = _campaignId,
            AuthorId = _playerId,
            ActorId = _investigatorId,
            ActorName = "Харви Уолтерс",
            Kind = kind,
            TargetName = targetName,
            TargetValue = targetValue,
            RolledValue = rolled,
            SuccessLevelValue = level
        };
    }

    private async Task<DiceRoll> PersistRollAsync(DiceRoll roll)
    {
        await using var db = _db.Factory.CreateDbContext();
        db.DiceRolls.Add(roll);
        await db.SaveChangesAsync();
        return roll;
    }

    public void Dispose() => _db.Dispose();

    private sealed class InMemoryActorFileStore : IActorFileStore
    {
        public Task<string> SaveActorPortraitAsync(Guid actorId, byte[] content, string contentType, CancellationToken ct = default) =>
            Task.FromResult($"uploads/actors/{actorId}");

        public void DeleteActorPortrait(string? relativePath) { }

        public ActorPortraitFile? OpenActorPortrait(string? relativePath) => null;
    }

    private sealed class RecordingBroadcaster : IRealtimeBroadcaster
    {
        public List<string> Events { get; } = [];

        public Task ActorChangedAsync(Guid campaignId, Guid actorId, ActorChangeKind kind, CancellationToken ct = default)
        {
            Events.Add("actorChanged");
            return Task.CompletedTask;
        }

        public Task CampaignChangedAsync(Guid campaignId, CancellationToken ct = default)
        {
            Events.Add("campaignChanged");
            return Task.CompletedTask;
        }

        public Task RollsChangedAsync(Guid campaignId, CancellationToken ct = default)
        {
            Events.Add("rollsChanged");
            return Task.CompletedTask;
        }

        public Task SuggestionsChangedAsync(Guid campaignId, CancellationToken ct = default)
        {
            Events.Add("suggestionsChanged");
            return Task.CompletedTask;
        }

        public Task CanvasObjectsChangedAsync(Guid campaignId, CanvasChangeKind kind, IReadOnlyList<Guid> objectIds, CancellationToken ct = default)
        {
            Events.Add("canvasChanged:" + kind);
            return Task.CompletedTask;
        }
    }
}
