using System.Text.Json;
using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Dice;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Domain.Rules;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Infrastructure.Services;

/// <summary>Вход создания предложения броска (ТЗ п. 4.6). Для SAN-предложения (TargetKey «san»)
/// SuccessLoss/FailLoss — выражения потери «успех/провал» вида «1» / «1d6» (глава 8).</summary>
public sealed record CreateSuggestionInput(
    Guid ActorId,
    string TargetKey,
    string Difficulty,
    int BonusDice,
    int PenaltyDice,
    Guid? TargetUserId,
    string? Reason,
    bool Hidden,
    int? ExpiresInMinutes,
    string? SuccessLoss = null,
    string? FailLoss = null);

/// <summary>Вход изменения условий предложения до нажатия «Бросить» (ТЗ п. 4.6).</summary>
public sealed record UpdateSuggestionInput(
    string? TargetKey,
    string? Difficulty,
    int? BonusDice,
    int? PenaltyDice,
    Guid? TargetUserId,
    string? Reason,
    bool? Hidden,
    int? ExpiresInMinutes);

/// <summary>Контекст исполнения броска: что проверялось и с какими модификаторами.</summary>
public sealed record RollContext(
    Guid? ActorId,
    string? ActorName,
    RollKind Kind,
    string? TargetName,
    int? TargetValue,
    Difficulty Difficulty,
    int BonusDice,
    int PenaltyDice,
    string? Expression,
    SuccessLevel? SuccessLevel,
    string? Reason,
    Guid? SuggestionId,
    Guid? OpposedGroupId,
    int? OpposedSide,
    Guid? PushOfRollId);

/// <summary>
/// Движок бросков 7e (ТЗ п. 2.1–2.8, 4.5–4.7): проверки навыков и характеристик,
/// SAN, урон, встречные, свободные и скрытые броски, pushed roll, трата Удачи,
/// предложения бросков и журнал с откатом изменений vitals.
/// Кости бросаются только на сервере — единая математика для всех участников (ТЗ п. 4.5).
/// </summary>
public sealed class RollService(
    IDbContextFactory<AppDbContext> dbFactory,
    IRealtimeBroadcaster broadcaster,
    ILogger<RollService> logger)
{
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private static readonly (string Key, string Label)[] Characteristics =
    [
        ("Str", "СИЛ"), ("Con", "ВЫН"), ("Siz", "ТЕЛ"), ("Dex", "ЛВК"),
        ("App", "НАР"), ("Int", "ИНТ"), ("Pow", "МОЩ"), ("Edu", "ОБР")
    ];

    // ── Цели проверки: «skill:Слуш», «char:Pow», «derived:Dodge» ──

    /// <summary>Человекочитаемое имя и текущее значение цели проверки; null — ключ не распознан.</summary>
    public static (string Name, int Value)? ResolveTarget(Actor actor, string targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return null;

        if (targetKey.StartsWith("skill:", StringComparison.Ordinal))
        {
            var name = targetKey["skill:".Length..].Trim();
            var skill = actor.Skills.Entries.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            return skill is null ? null : (skill.Name, skill.Value);
        }

        if (targetKey.StartsWith("char:", StringComparison.Ordinal))
        {
            var key = targetKey["char:".Length..].Trim();
            return key.ToLowerInvariant() switch
            {
                "str" => ("СИЛ", actor.Stats.Str),
                "con" => ("ВЫН", actor.Stats.Con),
                "siz" => ("ТЕЛ", actor.Stats.Siz),
                "dex" => ("ЛВК", actor.Stats.Dex),
                "app" => ("НАР", actor.Stats.App),
                "int" => ("ИНТ", actor.Stats.Int),
                "pow" => ("МОЩ", actor.Stats.Pow),
                "edu" => ("ОБР", actor.Stats.Edu),
                "luck" => ("Удача", actor.Stats.Luck),
                _ => null
            };
        }

        if (targetKey.StartsWith("derived:", StringComparison.Ordinal))
        {
            var key = targetKey["derived:".Length..].Trim();
            if (key.Equals("Dodge", StringComparison.OrdinalIgnoreCase))
            {
                return ("Уклонение", DerivedRules.Dodge(actor.Stats.Dex));
            }
        }

        return null;
    }

    /// <summary>Список целей проверки актора для интерфейса (навыки + характеристики + Уклонение).</summary>
    public static List<(string Key, string Name, int Value)> EnumerateTargets(Actor actor)
    {
        var targets = new List<(string Key, string Name, int Value)>();
        foreach (var skill in actor.Skills.Entries)
        {
            targets.Add(($"skill:{skill.Name}", skill.Name, skill.Value));
        }

        foreach (var (key, label) in Characteristics)
        {
            var value = key switch
            {
                "Str" => actor.Stats.Str,
                "Con" => actor.Stats.Con,
                "Siz" => actor.Stats.Siz,
                "Dex" => actor.Stats.Dex,
                "App" => actor.Stats.App,
                "Int" => actor.Stats.Int,
                "Pow" => actor.Stats.Pow,
                _ => actor.Stats.Edu
            };
            targets.Add(($"char:{key}", label, value));
        }

        targets.Add(("derived:Dodge", "Уклонение", DerivedRules.Dodge(actor.Stats.Dex)));
        return targets;
    }

    public static bool TryParseDifficulty(string? difficulty, out Difficulty parsed)
    {
        parsed = Difficulty.Regular;
        switch (difficulty?.Trim())
        {
            case "Regular" or "regular": parsed = Difficulty.Regular; return true;
            case "Hard" or "hard": parsed = Difficulty.Hard; return true;
            case "Extreme" or "extreme": parsed = Difficulty.Extreme; return true;
            default: return false;
        }
    }

    private static bool ValidateDice(int bonus, int penalty) => bonus is >= 0 and <= 10 && penalty is >= 0 and <= 10;

    // ── Предложения бросков (ТЗ п. 2.6, 4.6) ──

    public async Task<(RollSuggestion? Suggestion, string? ErrorCode)> CreateSuggestionAsync(
        Guid campaignId, Guid byUserId, CreateSuggestionInput input)
    {
        var isSanity = input.TargetKey.Trim().Equals("san", StringComparison.OrdinalIgnoreCase);

        if (!ValidateDice(input.BonusDice, input.PenaltyDice)) return (null, "invalid_dice");
        if (!TryParseDifficulty(input.Difficulty, out var difficulty)) return (null, "invalid_difficulty");

        // Глава 8: к проверкам Рассудка сложность и бонус-/штраф-кубы не применяются.
        if (isSanity) difficulty = Difficulty.Regular;

        RollFormula? successLossFormula = null;
        RollFormula? failLossFormula = null;
        if (isSanity)
        {
            successLossFormula = RollFormula.Parse(string.IsNullOrWhiteSpace(input.SuccessLoss) ? "1" : input.SuccessLoss);
            failLossFormula = RollFormula.Parse(string.IsNullOrWhiteSpace(input.FailLoss) ? "1d6" : input.FailLoss);
            if (successLossFormula is null || failLossFormula is null) return (null, "invalid_expression");
            if ((failLossFormula.MaxValue() ?? 0) <= 0) return (null, "invalid_expression");
        }

        await using var db = await dbFactory.CreateDbContextAsync();

        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return (null, "forbidden");

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == input.ActorId && a.CampaignId == campaignId);
        if (actor is null) return (null, "not_found");

        // SAN-предложение: цель — текущий рассудок; у чудовищ и при РАС 0 проверки нет.
        (string Name, int Value)? target;
        if (isSanity)
        {
            if (actor.Type == ActorType.Monster || actor.Stats.San <= 0) return (null, "san_not_tracked");
            target = ("РАС", actor.Stats.San);
        }
        else
        {
            target = ResolveTarget(actor, input.TargetKey);
            if (target is null) return (null, "invalid_target");
        }

        if (input.TargetUserId is { } targetUser &&
            !await db.CampaignMembers.AnyAsync(m => m.CampaignId == campaignId && m.UserId == targetUser))
        {
            return (null, "invalid_player");
        }

        var suggestion = new RollSuggestion
        {
            CampaignId = campaignId,
            ActorId = actor.Id,
            TargetUserId = input.TargetUserId,
            TargetKey = isSanity ? "san" : input.TargetKey.Trim(),
            Kind = isSanity ? RollSuggestionKind.Sanity : RollSuggestionKind.Check,
            SuccessLoss = successLossFormula?.Source ?? "1",
            FailLoss = failLossFormula?.Source ?? "1d6",
            TargetName = target.Value.Name,
            TargetValue = target.Value.Value,
            Difficulty = difficulty,
            BonusDice = isSanity ? 0 : input.BonusDice,
            PenaltyDice = isSanity ? 0 : input.PenaltyDice,
            Reason = ClipOrNull(input.Reason, 512),
            Hidden = input.Hidden,
            CreatedById = byUserId,
            ExpiresAt = input.ExpiresInMinutes is > 0 ? DateTimeOffset.UtcNow.AddMinutes(input.ExpiresInMinutes.Value) : null
        };

        db.RollSuggestions.Add(suggestion);

        var actorName = actor.Name;
        db.JournalEvents.Add(new JournalEvent
        {
            CampaignId = campaignId,
            Kind = JournalEvent.KindSuggestion,
            ActorId = actor.Id,
            SuggestionId = suggestion.Id,
            AuthorId = byUserId,
            PayloadJson = JsonSerializer.Serialize(new SuggestionPayload(
                actor.Id, actorName, "created", target.Value.Name, suggestion.Reason), PayloadJson)
        });

        await db.SaveChangesAsync();

        logger.LogInformation("Создано предложение броска {SuggestionId} в кампании {CampaignId}", suggestion.Id, campaignId);
        await broadcaster.SuggestionsChangedAsync(campaignId);
        await broadcaster.RollsChangedAsync(campaignId);
        return (suggestion, null);
    }

    public async Task<string?> UpdateSuggestionAsync(Guid suggestionId, Guid byUserId, UpdateSuggestionInput input)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var suggestion = await db.RollSuggestions.FirstOrDefaultAsync(s => s.Id == suggestionId);
        if (suggestion is null) return "not_found";
        if (!await CampaignService.IsKeeperAsync(db, suggestion.CampaignId, byUserId)) return "forbidden";
        if (suggestion.Status != RollSuggestionStatus.Active) return "suggestion_not_active";

        if (input.BonusDice is { } bonus || input.PenaltyDice is { } penalty)
        {
            var b = input.BonusDice ?? suggestion.BonusDice;
            var p = input.PenaltyDice ?? suggestion.PenaltyDice;
            if (!ValidateDice(b, p)) return "invalid_dice";
            suggestion.BonusDice = b;
            suggestion.PenaltyDice = p;
        }

        if (input.Difficulty is not null)
        {
            if (!TryParseDifficulty(input.Difficulty, out var difficulty)) return "invalid_difficulty";
            suggestion.Difficulty = difficulty;
        }

        if (input.TargetKey is not null)
        {
            var actor = await db.Actors.FirstAsync(a => a.Id == suggestion.ActorId);
            var target = ResolveTarget(actor, input.TargetKey);
            if (target is null) return "invalid_target";
            suggestion.TargetKey = input.TargetKey.Trim();
            suggestion.TargetName = target.Value.Name;
            suggestion.TargetValue = target.Value.Value;
        }

        if (input.TargetUserId is { } targetUser &&
            !await db.CampaignMembers.AnyAsync(m => m.CampaignId == suggestion.CampaignId && m.UserId == targetUser))
        {
            return "invalid_player";
        }

        if (input.TargetUserId is not null) suggestion.TargetUserId = input.TargetUserId;
        if (input.Reason is not null) suggestion.Reason = ClipOrNull(input.Reason, 512);
        if (input.Hidden is { } hidden) suggestion.Hidden = hidden;
        if (input.ExpiresInMinutes is { } minutes)
        {
            suggestion.ExpiresAt = minutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(minutes) : null;
        }

        await db.SaveChangesAsync();
        await broadcaster.SuggestionsChangedAsync(suggestion.CampaignId);
        return null;
    }

    public async Task<string?> CancelSuggestionAsync(Guid suggestionId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var suggestion = await db.RollSuggestions.FirstOrDefaultAsync(s => s.Id == suggestionId);
        if (suggestion is null) return "not_found";
        if (!await CampaignService.IsKeeperAsync(db, suggestion.CampaignId, byUserId)) return "forbidden";
        if (suggestion.Status != RollSuggestionStatus.Active) return "suggestion_not_active";

        suggestion.Status = RollSuggestionStatus.Cancelled;
        suggestion.ResolvedAt = DateTimeOffset.UtcNow;

        var actorName = await db.Actors.Where(a => a.Id == suggestion.ActorId)
            .Select(a => a.Name).FirstOrDefaultAsync() ?? suggestion.TargetName;

        db.JournalEvents.Add(new JournalEvent
        {
            CampaignId = suggestion.CampaignId,
            Kind = JournalEvent.KindSuggestion,
            ActorId = suggestion.ActorId,
            SuggestionId = suggestion.Id,
            AuthorId = byUserId,
            PayloadJson = JsonSerializer.Serialize(new SuggestionPayload(
                suggestion.ActorId, actorName, "cancelled", suggestion.TargetName, suggestion.Reason), PayloadJson)
        });

        await db.SaveChangesAsync();
        await broadcaster.SuggestionsChangedAsync(suggestion.CampaignId);
        return null;
    }

    /// <summary>Активные предложения для вызывающего (ТЗ п. 4.6): Хранитель — все,
    /// игрок — адресованные ему или «кто первый» по его сыщику, наблюдатель — ни одного.</summary>
    public async Task<List<RollSuggestion>> ListSuggestionsForUserAsync(Guid campaignId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == campaignId && m.UserId == userId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return [];

        var query = db.RollSuggestions.AsNoTracking().Where(s => s.CampaignId == campaignId);
        if (role == CampaignRole.Keeper)
        {
            query = query.Where(s => s.Status == RollSuggestionStatus.Active);
        }
        else if (role == CampaignRole.Player)
        {
            query = query.Where(s =>
                s.Status == RollSuggestionStatus.Active &&
                (s.TargetUserId == userId || (s.TargetUserId == null && s.Actor.PlayerId == userId)));
        }
        else
        {
            return [];
        }

        var suggestions = await query.ToListAsync();

        // SQLite не сортирует по DateTimeOffset (заметка Фазы 0) — упорядочивание в памяти.
        var now = DateTimeOffset.UtcNow;
        return suggestions
            .Where(s => s.ExpiresAt is not { } e || e >= now)
            .OrderBy(s => s.CreatedAt)
            .ToList();
    }

    /// <summary>Исполнение предложения: игрок нажимает «Бросить» (ТЗ п. 2.6, 4.6).</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> ExecuteSuggestionAsync(
        Guid suggestionId, Guid byUserId, int luckToSpend)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var suggestion = await db.RollSuggestions.FirstOrDefaultAsync(s => s.Id == suggestionId);
        if (suggestion is null) return (null, "not_found");

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == suggestion.CampaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return (null, "not_found");

        if (suggestion.Status != RollSuggestionStatus.Active) return (null, "suggestion_not_active");
        if (suggestion.ExpiresAt is { } expires && expires < DateTimeOffset.UtcNow) return (null, "suggestion_expired");

        var actor = await db.Actors.FirstAsync(a => a.Id == suggestion.ActorId);
        var isKeeper = role == CampaignRole.Keeper;

        // Право бросить: адресат, игрок-владелец («кто первый») или Хранитель.
        if (!isKeeper)
        {
            var allowed = suggestion.TargetUserId == byUserId ||
                          (suggestion.TargetUserId is null && actor.PlayerId == byUserId);
            if (!allowed) return (null, "forbidden");
        }

        // SAN-предложение (ТЗ п. 4.5–4.6, глава 8): Хранитель задал потери, игрок бросает —
        // сервер выполняет полную механику: d100 против РАС, потеря, ИНТ-проверка, безумие.
        // Удача к проверкам Рассудка не применяется, поэтому ветка до логики lucky-кубов.
        if (suggestion.Kind == RollSuggestionKind.Sanity)
        {
            var successLoss = RollFormula.Parse(suggestion.SuccessLoss);
            var failLoss = RollFormula.Parse(suggestion.FailLoss);
            if (successLoss is null || failLoss is null) return (null, "invalid_expression");

            var (sanRoll, sanError) = await PerformSanityAsync(
                db, suggestion.CampaignId, byUserId, actor, successLoss, failLoss,
                suggestion.Reason, suggestion.Id);
            if (sanError is not null) return (null, sanError);

            suggestion.Status = RollSuggestionStatus.Completed;
            suggestion.RollId = sanRoll!.Id;
            suggestion.ResolvedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync();

            logger.LogInformation("SAN-предложение {SuggestionId} исполнено броском {RollId} ({Level})",
                suggestion.Id, sanRoll.Id, sanRoll.SuccessLevelValue);
            await broadcaster.ActorChangedAsync(suggestion.CampaignId, actor.Id, ActorChangeKind.Updated);
            await broadcaster.RollsChangedAsync(suggestion.CampaignId);
            await broadcaster.SuggestionsChangedAsync(suggestion.CampaignId);
            return (sanRoll, null);
        }

        luckToSpend = Math.Max(0, luckToSpend);
        var campaign = await db.Campaigns.AsNoTracking().FirstAsync(c => c.Id == suggestion.CampaignId);
        var luckContext = await ResolveLuckContextAsync(db, campaign, actor, suggestion.TargetKey);

        var roll = PerformCheck(
            actor.Name,
            suggestion.TargetKey,
            suggestion.TargetName,
            suggestion.TargetValue,
            suggestion.Difficulty,
            suggestion.BonusDice,
            suggestion.PenaltyDice,
            suggestion.Reason,
            suggestion.Hidden,
            suggestionId: suggestion.Id,
            luckContext: luckContext,
            luckCommitment: luckToSpend);

        roll.AuthorId = byUserId;
        roll.CampaignId = suggestion.CampaignId;
        roll.ActorId = actor.Id;
        db.DiceRolls.Add(roll);

        suggestion.Status = RollSuggestionStatus.Completed;
        suggestion.RollId = roll.Id;
        suggestion.ResolvedAt = DateTimeOffset.UtcNow;

        if (roll.LuckSpent > 0)
        {
            await ApplyLuckSpendAsync(db, suggestion.CampaignId, byUserId, actor.Id, actor.Name, roll.LuckSpent);
        }

        db.JournalEvents.Add(JournalEventForRoll(suggestion.CampaignId, byUserId, roll));

        await db.SaveChangesAsync();

        logger.LogInformation("Предложение {SuggestionId} исполнено броском {RollId} ({Level})",
            suggestion.Id, roll.Id, roll.SuccessLevelValue);
        await broadcaster.RollsChangedAsync(suggestion.CampaignId);
        await broadcaster.SuggestionsChangedAsync(suggestion.CampaignId);
        return (roll, null);
    }

    // ── Проверки Хранителя и самостоятельные броски игроков ──

    /// <summary>Прямая проверка Хранителя (ТЗ п. 4.5): публичная или скрытая.</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> RollCheckAsync(
        Guid campaignId, Guid byUserId, Guid actorId, string targetKey, string difficulty,
        int bonusDice, int penaltyDice, bool hidden, string? reason)
    {
        if (!ValidateDice(bonusDice, penaltyDice)) return (null, "invalid_dice");
        if (!TryParseDifficulty(difficulty, out var parsedDifficulty)) return (null, "invalid_difficulty");

        await using var db = await dbFactory.CreateDbContextAsync();
        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return (null, "forbidden");

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId && a.CampaignId == campaignId);
        if (actor is null) return (null, "not_found");

        var target = ResolveTarget(actor, targetKey);
        if (target is null) return (null, "invalid_target");

        var roll = PerformCheck(
            actor.Name, targetKey, target.Value.Name, target.Value.Value, parsedDifficulty,
            bonusDice, penaltyDice, reason, hidden);

        roll.AuthorId = byUserId;
        roll.CampaignId = campaignId;
        roll.ActorId = actor.Id;
        db.DiceRolls.Add(roll);
        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, roll));
        await db.SaveChangesAsync();

        await broadcaster.RollsChangedAsync(campaignId);
        return (roll, null);
    }

    /// <summary>Самостоятельный бросок игрока (ТЗ п. 2.7, 4.6): свой сыщик, если разрешено настройкой.</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> SelfRollAsync(
        Guid campaignId, Guid byUserId, Guid actorId, string targetKey, string difficulty,
        int bonusDice, int penaltyDice, string? reason, int luckToSpend)
    {
        if (!ValidateDice(bonusDice, penaltyDice)) return (null, "invalid_dice");
        if (!TryParseDifficulty(difficulty, out var parsedDifficulty)) return (null, "invalid_difficulty");

        await using var db = await dbFactory.CreateDbContextAsync();

        var campaign = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == campaignId);
        if (campaign is null) return (null, "not_found");
        if (!campaign.Options.AllowPlayerSelfRolls) return (null, "self_rolls_disabled");

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == campaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return (null, "not_found");

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId && a.CampaignId == campaignId);
        if (actor is null) return (null, "not_found");

        // Игрок бросает только от имени своего сыщика; Хранитель может и за других.
        if (role != CampaignRole.Keeper && actor.PlayerId != byUserId) return (null, "forbidden");

        var target = ResolveTarget(actor, targetKey);
        if (target is null) return (null, "invalid_target");

        luckToSpend = Math.Max(0, luckToSpend);
        var luckContext = await ResolveLuckContextAsync(db, campaign, actor, targetKey);

        var roll = PerformCheck(
            actor.Name, targetKey, target.Value.Name, target.Value.Value, parsedDifficulty,
            bonusDice, penaltyDice, reason, hidden: false,
            luckContext: luckContext, luckCommitment: luckToSpend);

        roll.AuthorId = byUserId;
        roll.CampaignId = campaignId;
        roll.ActorId = actor.Id;
        db.DiceRolls.Add(roll);

        if (roll.LuckSpent > 0)
        {
            await ApplyLuckSpendAsync(db, campaignId, byUserId, actor.Id, actor.Name, roll.LuckSpent);
        }

        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, roll));
        await db.SaveChangesAsync();

        await broadcaster.RollsChangedAsync(campaignId);
        return (roll, null);
    }

    /// <summary>Свободный бросок (ТЗ п. 4.5): произвольная формула, опционально от имени актора (для БкУ).</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> FreeRollAsync(
        Guid campaignId, Guid byUserId, Guid? actorId, string expression, bool hidden, string? reason)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == campaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return (null, "not_found");

        var campaign = await db.Campaigns.AsNoTracking().FirstAsync(c => c.Id == campaignId);
        if (role != CampaignRole.Keeper && !campaign.Options.AllowPlayerSelfRolls) return (null, "self_rolls_disabled");

        Actor? actor = null;
        string? damageBonus = null;
        if (actorId is { } id)
        {
            actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == id && a.CampaignId == campaignId);
            if (actor is null) return (null, "not_found");
            if (role != CampaignRole.Keeper && actor.PlayerId != byUserId) return (null, "forbidden");
            var (dbFormula, _) = DerivedRules.DamageBonusAndBuild(actor.Stats.Str, actor.Stats.Siz);
            damageBonus = dbFormula;
        }

        var formula = RollFormula.Parse(expression);
        if (formula is null) return (null, "invalid_expression");

        var result = formula.Evaluate(SystemRandomSource.Shared, damageBonus);
        if (result is null) return (null, "invalid_expression");

        var roll = new DiceRoll
        {
            CampaignId = campaignId,
            AuthorId = byUserId,
            ActorId = actor?.Id,
            ActorName = actor?.Name,
            Kind = RollKind.Free,
            TargetName = "Свободный бросок",
            Expression = formula.Source,
            RolledValue = result.Total,
            BreakdownJson = JsonSerializer.Serialize(new FormulaBreakdownPayload(result.Breakdown), PayloadJson),
            Hidden = hidden,
            Reason = ClipOrNull(reason, 512)
        };

        db.DiceRolls.Add(roll);
        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, roll));
        await db.SaveChangesAsync();

        await broadcaster.RollsChangedAsync(campaignId);
        return (roll, null);
    }

    /// <summary>Проверка Рассудка Хранителем (ТЗ п. 2.3, 4.5): потеря «1/1d6», ИНТ-проверка
    /// при тяжёлой потере, временное безумие; списание РАС с событием журнала для отката.</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> RollSanityAsync(
        Guid campaignId, Guid byUserId, Guid actorId, string successLoss, string failLoss, string? reason)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return (null, "forbidden");

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId && a.CampaignId == campaignId);
        if (actor is null) return (null, "not_found");

        var successFormula = RollFormula.Parse(successLoss);
        var failFormula = RollFormula.Parse(failLoss);
        if (successFormula is null || failFormula is null) return (null, "invalid_expression");

        var (roll, error) = await PerformSanityAsync(
            db, campaignId, byUserId, actor, successFormula, failFormula, reason, suggestionId: null);
        if (error is not null) return (null, error);

        await db.SaveChangesAsync();

        logger.LogInformation("Проверка РАС актора {ActorId}: {Level}, потеря {Loss}, исход {Outcome}",
            actorId, roll!.SuccessLevelValue, roll.SanLossApplied, roll.SanOutcomeValue);
        await broadcaster.ActorChangedAsync(campaignId, actor.Id, ActorChangeKind.Updated);
        await broadcaster.RollsChangedAsync(campaignId);
        return (roll, null);
    }

    /// <summary>Ядро проверки Рассудка (глава 8), общее для прямого SAN-броска Хранителя и
    /// SAN-предложения игроку: d100 против текущего РАС без модификаторов; потеря по уровню
    /// (крах — максимум); ИНТ-проверка при потере ≥ 5 — временное безумие (1d10 часов);
    /// РАС до нуля — неизлечимое безумие. Добавляет бросок, ИНТ-бросок и vitals-событие
    /// в контекст (без SaveChanges); проверку отслеживания РАС выполняет вызывающий код.</summary>
    private async Task<(DiceRoll? Roll, string? ErrorCode)> PerformSanityAsync(
        AppDbContext db, Guid campaignId, Guid authorId, Actor actor,
        RollFormula successFormula, RollFormula failFormula, string? reason, Guid? suggestionId)
    {
        if (actor.Type == ActorType.Monster || actor.Stats.San <= 0) return (null, "san_not_tracked");

        // Книга Хранителя, глава 8: бонусные и штрафные кости к проверкам Рассудка не применяются.
        var (sanRoll, level) = CheckRules.RollSanity(SystemRandomSource.Shared, actor.Stats.San);

        // Потеря: при успехе — до черты, при провале — после; крах — максимум возможной потери.
        var lossFormula = level == SuccessLevel.Regular ? successFormula : failFormula;
        var rawLoss = level == SuccessLevel.Fumble
            ? failFormula.MaxValue()
            : lossFormula.Evaluate(SystemRandomSource.Shared)?.Total;
        var loss = Math.Max(0, Math.Min(rawLoss ?? 0, actor.Stats.San));

        var outcome = SanOutcome.None;
        Guid? intRollId = null;
        int? insanityHours = null;

        if (loss >= CheckRules.TemporaryInsanityThreshold && actor.Stats.San - loss > 0)
        {
            if (CheckRules.IsTemporaryInsanity(SystemRandomSource.Shared, actor.Stats.Int, loss))
            {
                outcome = SanOutcome.TemporaryInsanity;
                insanityHours = CheckRules.TemporaryInsanityHours(SystemRandomSource.Shared);
                AddUniqueCondition(actor.Gear.Conditions, $"Временное безумие ({insanityHours} ч)");
                AddUniqueItem(actor.Gear.Effects, $"Приступ безумия после потери {loss} РАС: {reason ?? "ужас"}".Trim());
            }
            else
            {
                outcome = SanOutcome.Rationalized;
            }
        }

        var before = VitalsSnapshotOf(actor);
        actor.Stats.San = Math.Max(0, actor.Stats.San - loss);
        if (actor.Stats.San == 0)
        {
            outcome = SanOutcome.IncurableInsanity;
            AddUniqueCondition(actor.Gear.Conditions, "Неизлечимое безумие");
        }

        var after = VitalsSnapshotOf(actor);
        actor.UpdatedAt = DateTimeOffset.UtcNow;

        var roll = new DiceRoll
        {
            CampaignId = campaignId,
            AuthorId = authorId,
            ActorId = actor.Id,
            ActorName = actor.Name,
            Kind = RollKind.San,
            TargetName = "РАС",
            // Значение фиксируется до списания: в журнале видно, против чего бросали.
            TargetValue = actor.Stats.San + loss,
            RolledValue = sanRoll.Value,
            BreakdownJson = JsonSerializer.Serialize(
                new PercentileBreakdownDto(sanRoll.UnitsDie, sanRoll.TensCandidates, sanRoll.ChosenTens, sanRoll.Value), PayloadJson),
            SuccessLevelValue = level,
            Expression = $"{successFormula.Source}/{failFormula.Source}",
            SanLossApplied = loss,
            SanOutcomeValue = outcome,
            SuggestionId = suggestionId,
            Hidden = false,
            Reason = ClipOrNull(reason, 512)
        };

        db.DiceRolls.Add(roll);
        db.JournalEvents.Add(JournalEventForRoll(campaignId, authorId, roll));

        if (outcome == SanOutcome.TemporaryInsanity)
        {
            var intRoll = new DiceRoll
            {
                CampaignId = campaignId,
                AuthorId = authorId,
                ActorId = actor.Id,
                ActorName = actor.Name,
                Kind = RollKind.Characteristic,
                TargetName = "ИНТ",
                TargetValue = actor.Stats.Int,
                RolledValue = 0,
                SuccessLevelValue = SuccessLevel.Regular,
                Reason = "Проверка на временное безумие (потеря ≥ 5 РАС)"
            };
            db.DiceRolls.Add(intRoll);
            db.JournalEvents.Add(JournalEventForRoll(campaignId, authorId, intRoll));
            intRollId = intRoll.Id;
        }

        db.JournalEvents.Add(new JournalEvent
        {
            CampaignId = campaignId,
            Kind = JournalEvent.KindVitals,
            ActorId = actor.Id,
            RollId = roll.Id,
            AuthorId = authorId,
            PayloadJson = JsonSerializer.Serialize(new VitalsPayload(
                actor.Id, actor.Name, "san",
                Before: before, After: after,
                SanLoss: loss, SanOutcome: outcome.ToString(),
                DamageApplied: null, Armor: null, MajorWound: false, InstantDeath: false,
                IntCheckRollId: intRollId, TemporaryInsanityHours: insanityHours,
                RestoredEventId: null), PayloadJson)
        });

        return ((DiceRoll?)roll, null);
    }

    /// <summary>Бросок урона (ТЗ п. 2.3, 4.5): формула с токеном БкУ, броня, применение к цели.</summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> RollDamageAsync(
        Guid campaignId, Guid byUserId, Guid? attackerActorId, string expression,
        int armor, Guid? targetActorId, bool apply, string? reason)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return (null, "forbidden");

        Actor? attacker = null;
        string? damageBonus = null;
        if (attackerActorId is { } attackerId)
        {
            attacker = await db.Actors.FirstOrDefaultAsync(a => a.Id == attackerId && a.CampaignId == campaignId);
            if (attacker is null) return (null, "not_found");
            var (dbFormula, _) = DerivedRules.DamageBonusAndBuild(attacker.Stats.Str, attacker.Stats.Siz);
            damageBonus = dbFormula;
        }

        Actor? target = null;
        if (targetActorId is { } targetId)
        {
            target = await db.Actors.FirstOrDefaultAsync(a => a.Id == targetId && a.CampaignId == campaignId);
            if (target is null) return (null, "not_found");
        }

        if (apply && target is null) return (null, "invalid_target");

        var formula = RollFormula.Parse(expression);
        if (formula is null) return (null, "invalid_expression");

        var result = formula.Evaluate(SystemRandomSource.Shared, damageBonus);
        if (result is null) return (null, "invalid_expression");

        armor = Math.Max(0, armor);
        var damage = Math.Max(0, result.Total - armor);
        var breakdown = new List<string> { result.Breakdown };
        if (armor > 0) breakdown.Add($"Броня −{armor}");

        var roll = new DiceRoll
        {
            CampaignId = campaignId,
            AuthorId = byUserId,
            ActorId = attacker?.Id,
            ActorName = attacker?.Name,
            Kind = RollKind.Damage,
            TargetName = target is null ? "Урон" : $"Урон → {target.Name}",
            Expression = formula.Source,
            RolledValue = damage,
            BreakdownJson = JsonSerializer.Serialize(new FormulaBreakdownPayload(string.Join("; ", breakdown)), PayloadJson),
            DamageApplied = apply ? damage : null,
            Hidden = false,
            Reason = ClipOrNull(reason, 512)
        };

        db.DiceRolls.Add(roll);
        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, roll));

        if (apply && target is not null)
        {
            var before = VitalsSnapshotOf(target);
            var maxHp = DerivedRules.MaxHp(target.Stats.Con, target.Stats.Siz);
            var (majorWound, instantDeath) = CheckRules.ClassifyDamage(damage, maxHp);

            target.Stats.Hp = Math.Max(0, target.Stats.Hp - damage);
            if (instantDeath) AddUniqueCondition(target.Gear.Conditions, "Мёртв");
            else if (majorWound) AddUniqueCondition(target.Gear.Conditions, "Серьёзная рана");
            if (target.Stats.Hp == 0 && !instantDeath)
            {
                AddUniqueCondition(target.Gear.Conditions, majorWound ? "При смерти" : "Без сознания");
            }

            var after = VitalsSnapshotOf(target);
            target.UpdatedAt = DateTimeOffset.UtcNow;

            db.JournalEvents.Add(new JournalEvent
            {
                CampaignId = campaignId,
                Kind = JournalEvent.KindVitals,
                ActorId = target.Id,
                RollId = roll.Id,
                AuthorId = byUserId,
                PayloadJson = JsonSerializer.Serialize(new VitalsPayload(
                    target.Id, target.Name, "damage",
                    Before: before, After: after,
                    SanLoss: null, SanOutcome: null,
                    DamageApplied: damage, Armor: armor, MajorWound: majorWound, InstantDeath: instantDeath,
                    IntCheckRollId: null, TemporaryInsanityHours: null,
                    RestoredEventId: null), PayloadJson)
            });
        }

        await db.SaveChangesAsync();

        await broadcaster.RollsChangedAsync(campaignId);
        if (apply && target is not null)
        {
            await broadcaster.ActorChangedAsync(campaignId, target.Id, ActorChangeKind.Updated);
        }

        return (roll, null);
    }

    /// <summary>Встречный бросок (ТЗ п. 2.3, 4.5): две стороны, победитель по уровням успеха
    /// и значению навыка (глава 5 «Встречные проверки»). Бросает Хранитель.</summary>
    public async Task<(List<DiceRoll> Rolls, int WinnerSide, bool Draw, string? ErrorCode)> RollOpposedAsync(
        Guid campaignId, Guid byUserId, Guid actorIdA, string targetKeyA, int bonusA, int penaltyA,
        Guid actorIdB, string targetKeyB, int bonusB, int penaltyB, string? reason)
    {
        if (!ValidateDice(bonusA, penaltyA) || !ValidateDice(bonusB, penaltyB)) return ([], 0, false, "invalid_dice");

        await using var db = await dbFactory.CreateDbContextAsync();
        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return ([], 0, false, "forbidden");

        var actorA = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorIdA && a.CampaignId == campaignId);
        var actorB = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorIdB && a.CampaignId == campaignId);
        if (actorA is null || actorB is null) return ([], 0, false, "not_found");

        var targetA = ResolveTarget(actorA, targetKeyA);
        var targetB = ResolveTarget(actorB, targetKeyB);
        if (targetA is null || targetB is null) return ([], 0, false, "invalid_target");

        var groupId = Guid.NewGuid();

        var rollA = PerformCheck(actorA.Name, targetKeyA, targetA.Value.Name, targetA.Value.Value,
            Difficulty.Regular, bonusA, penaltyA, reason, hidden: false, opposedGroupId: groupId, opposedSide: 1);
        var rollB = PerformCheck(actorB.Name, targetKeyB, targetB.Value.Name, targetB.Value.Value,
            Difficulty.Regular, bonusB, penaltyB, reason, hidden: false, opposedGroupId: groupId, opposedSide: 2);

        rollA.AuthorId = byUserId;
        rollA.CampaignId = campaignId;
        rollA.ActorId = actorA.Id;
        rollB.AuthorId = byUserId;
        rollB.CampaignId = campaignId;
        rollB.ActorId = actorB.Id;

        var outcome = CheckRules.ResolveOpposed(
            rollA.SuccessLevelValue!.Value, targetA.Value.Value,
            rollB.SuccessLevelValue!.Value, targetB.Value.Value);

        db.DiceRolls.AddRange([rollA, rollB]);
        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, rollA));
        db.JournalEvents.Add(JournalEventForRoll(campaignId, byUserId, rollB));
        await db.SaveChangesAsync();

        await broadcaster.RollsChangedAsync(campaignId);
        return ([rollA, rollB], outcome.WinnerSide, outcome.Draw, null);
    }

    // ── Удача: трата до/после и бросок с риском (ТЗ п. 2.3, 4.5) ──

    /// <summary>
    /// Трата Удачи после провала (ТЗ п. 4.5 «после»): автор броска (или Хранитель)
    /// переводит провал в обычный успех, списывая нужное число пунктов 1:1.
    /// </summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> SpendLuckAsync(Guid rollId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var roll = await db.DiceRolls.FirstOrDefaultAsync(r => r.Id == rollId);
        if (roll is null) return (null, "not_found");

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == roll.CampaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return (null, "not_found");
        if (roll.AuthorId != byUserId && role != CampaignRole.Keeper) return (null, "forbidden");

        var error = await ApplyLuckToRollAsync(db, roll);
        if (error is not null) return (null, error);

        await db.SaveChangesAsync();
        await broadcaster.RollsChangedAsync(roll.CampaignId);
        return (roll, null);
    }

    private async Task<string?> ApplyLuckToRollAsync(AppDbContext db, DiceRoll roll)
    {
        var campaign = await db.Campaigns.AsNoTracking().FirstAsync(c => c.Id == roll.CampaignId);
        if (!campaign.Options.LuckEnabled) return "luck_disabled";
        if (roll.Hidden) return "cannot_spend_luck";
        if (roll.Pushed) return "cannot_push";          // повторная проверка — удача не тратится
        if (roll.LuckSpent > 0) return "cannot_spend_luck";
        if (roll.OpposedGroupId is not null) return "cannot_spend_luck";
        if (roll.Kind is RollKind.Luck or RollKind.San or RollKind.Damage or RollKind.Free)
        {
            // Книга Хранителя: Удачу нельзя тратить на проверки Удачи, урона и Рассудка.
            return "cannot_spend_luck";
        }

        if (roll.SuccessLevelValue is not SuccessLevel.Failure) return "cannot_spend_luck";
        if (roll.TargetValue is not { } value) return "cannot_spend_luck";
        if (roll.ActorId is not { } actorId) return "cannot_spend_luck";

        var needed = CheckRules.LuckNeeded(roll.RolledValue, value);
        if (needed is null or <= 0) return "cannot_spend_luck";

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return "not_found";
        if (actor.Stats.Luck < needed.Value) return "not_enough_luck";

        await ApplyLuckSpendAsync(db, roll.CampaignId, roll.AuthorId, actor.Id, actor.Name, needed.Value);

        roll.LuckSpent = needed.Value;
        roll.SuccessLevelValue = SuccessLevel.Regular;

        logger.LogInformation("Удача потрачена на бросок {RollId}: {Needed} пунктов", roll.Id, needed.Value);
        await broadcaster.ActorChangedAsync(roll.CampaignId, actor.Id, ActorChangeKind.Updated);
        return null;
    }

    /// <summary>
    /// Бросок с риском (ТЗ п. 2.3, 4.5): повторная попытка после провала обычной проверки.
    /// Последствия провала описывает Хранитель; удача на повторную проверку не тратится.
    /// </summary>
    public async Task<(DiceRoll? Roll, string? ErrorCode)> PushRollAsync(Guid rollId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var original = await db.DiceRolls.FirstOrDefaultAsync(r => r.Id == rollId);
        if (original is null) return (null, "not_found");

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == original.CampaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return (null, "not_found");
        if (original.AuthorId != byUserId && role != CampaignRole.Keeper) return (null, "forbidden");

        if (original.Kind is not (RollKind.Skill or RollKind.Characteristic)) return (null, "cannot_push");
        if (original.SuccessLevelValue is not (SuccessLevel.Failure)) return (null, "cannot_push");
        if (original.Pushed || original.PushOfRollId is not null) return (null, "cannot_push"); // уже повторная
        if (original.OpposedGroupId is not null) return (null, "cannot_push");

        var pushed = PerformCheck(
            original.ActorName ?? "",
            original.TargetKey,
            original.TargetName ?? "",
            original.TargetValue ?? 0,
            original.Difficulty,
            original.BonusDice,
            original.PenaltyDice,
            original.Reason,
            original.Hidden,
            kindOverride: original.Kind,
            pushOfRollId: original.Id);

        pushed.Pushed = true;
        pushed.AuthorId = byUserId;
        pushed.CampaignId = original.CampaignId;
        pushed.ActorId = original.ActorId;

        db.DiceRolls.Add(pushed);
        db.JournalEvents.Add(JournalEventForRoll(original.CampaignId, byUserId, pushed));
        await db.SaveChangesAsync();

        logger.LogInformation("Бросок с риском {RollId} по исходному {OriginalId}", pushed.Id, original.Id);
        await broadcaster.RollsChangedAsync(original.CampaignId);
        return (pushed, null);
    }

    // ── Журнал (ТЗ п. 2.5, 4.7) ──

    public async Task<List<JournalEntryDto>> ListJournalAsync(
        Guid campaignId, Guid userId, Guid? actorId, string? kind, Guid? authorId, int take)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == campaignId && m.UserId == userId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return [];

        var isKeeper = role == CampaignRole.Keeper;
        take = Math.Clamp(take, 10, 300);

        var query = db.JournalEvents.AsNoTracking().Where(e => e.CampaignId == campaignId);
        if (actorId is { } a) query = query.Where(e => e.ActorId == a);
        if (authorId is { } u) query = query.Where(e => e.AuthorId == u);
        if (!string.IsNullOrWhiteSpace(kind) && kind != "all")
        {
            query = kind switch
            {
                "roll" => query.Where(e => e.Kind == JournalEvent.KindRoll),
                "vitals" => query.Where(e => e.Kind == JournalEvent.KindVitals || e.Kind == JournalEvent.KindVitalsRestored),
                "suggestion" => query.Where(e => e.Kind == JournalEvent.KindSuggestion),
                _ => query
            };
        }

        // SQLite не сортирует по DateTimeOffset — выборка и упорядочивание в памяти (заметка Фазы 0).
        var events = await query.ToListAsync();
        var selected = events
            .OrderByDescending(e => e.CreatedAt)
            .Take(take)
            .ToList();

        var rollIds = selected.Where(e => e.RollId is not null).Select(e => e.RollId!.Value).Distinct().ToList();
        var rolls = rollIds.Count == 0
            ? new Dictionary<Guid, DiceRoll>()
            : await db.DiceRolls.AsNoTracking().Where(r => rollIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id);

        // Отметки об откатах: восстановление ссылается на исходное событие vitals.
        var restoredRefs = await db.JournalEvents.AsNoTracking()
            .Where(e => e.CampaignId == campaignId && e.Kind == JournalEvent.KindVitalsRestored)
            .ToListAsync();
        var undoneEventIds = new HashSet<Guid>(
            restoredRefs
                .Select(e => TryDeserialize<VitalsPayload>(e.PayloadJson)?.RestoredEventId ?? Guid.Empty)
                .Where(id => id != Guid.Empty));

        var userIds = selected.Where(e => e.AuthorId is not null).Select(e => e.AuthorId!.Value).Distinct().ToList();
        var userNames = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName);

        var entries = new List<JournalEntryDto>(selected.Count);
        foreach (var e in selected)
        {
            switch (e.Kind)
            {
                case JournalEvent.KindRoll when e.RollId is { } rid && rolls.TryGetValue(rid, out var roll):
                    entries.Add(new JournalEntryDto(e.Id, "roll", e.CreatedAt, e.AuthorId,
                        ToRollDto(roll, userNames.GetValueOrDefault(roll.AuthorId), isKeeper), null, null));
                    break;

                case JournalEvent.KindVitals:
                {
                    var payload = TryDeserialize<VitalsPayload>(e.PayloadJson);
                    if (payload is null) break;
                    entries.Add(new JournalEntryDto(e.Id, "vitals", e.CreatedAt, e.AuthorId, null,
                        new VitalsEventDto(
                            e.Id, payload.ActorId, payload.ActorName, payload.Cause,
                            payload.Before.ToDto(), payload.After.ToDto(),
                            payload.SanLoss, payload.SanOutcome, payload.DamageApplied, payload.Armor,
                            payload.MajorWound, payload.InstantDeath,
                            payload.IntCheckRollId, payload.TemporaryInsanityHours,
                            CanUndo: isKeeper, Undone: undoneEventIds.Contains(e.Id),
                            e.CreatedAt), null));
                    break;
                }

                case JournalEvent.KindVitalsRestored:
                {
                    var payload = TryDeserialize<VitalsPayload>(e.PayloadJson);
                    if (payload is null) break;
                    entries.Add(new JournalEntryDto(e.Id, "restore", e.CreatedAt, e.AuthorId, null,
                        new VitalsEventDto(
                            e.Id, payload.ActorId, payload.ActorName, "restored",
                            payload.Before.ToDto(), payload.After.ToDto(),
                            payload.SanLoss, payload.SanOutcome, payload.DamageApplied, payload.Armor,
                            payload.MajorWound, payload.InstantDeath,
                            payload.IntCheckRollId, payload.TemporaryInsanityHours,
                            CanUndo: false, Undone: false,
                            e.CreatedAt), null));
                    break;
                }

                case JournalEvent.KindSuggestion:
                {
                    var payload = TryDeserialize<SuggestionPayload>(e.PayloadJson);
                    if (payload is null) break;
                    entries.Add(new JournalEntryDto(e.Id, "suggestion", e.CreatedAt, e.AuthorId, null, null,
                        new SuggestionJournalDto(
                            e.SuggestionId ?? Guid.Empty, payload.ActorId, payload.ActorName,
                            payload.Action, payload.TargetName, payload.Reason, e.CreatedAt)));
                    break;
                }
            }
        }

        return entries;
    }

    /// <summary>Откат изменения vitals (ТЗ п. 2.8): возвращает ПЗ/ПМ/РАС/Удачу и состояния
    /// к снимку «до». Только Хранитель, не старше суток, без повторного отката.</summary>
    public async Task<string?> UndoVitalsAsync(Guid eventId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var e = await db.JournalEvents.FirstOrDefaultAsync(x => x.Id == eventId);
        if (e is null) return "not_found";
        if (!await CampaignService.IsKeeperAsync(db, e.CampaignId, byUserId)) return "forbidden";
        if (e.Kind != JournalEvent.KindVitals) return "cannot_undo";
        if (e.CreatedAt < DateTimeOffset.UtcNow.AddHours(-24)) return "cannot_undo";

        var alreadyRestored = await db.JournalEvents.AnyAsync(x =>
            x.CampaignId == e.CampaignId &&
            x.Kind == JournalEvent.KindVitalsRestored &&
            x.PayloadJson.Contains(e.Id.ToString()));
        if (alreadyRestored) return "cannot_undo";

        var payload = TryDeserialize<VitalsPayload>(e.PayloadJson);
        if (payload is null) return "cannot_undo";

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == payload.ActorId);
        if (actor is null) return "not_found";

        actor.Stats.Hp = Math.Clamp(payload.Before.Hp, 0, 999);
        actor.Stats.Mp = Math.Clamp(payload.Before.Mp, 0, 999);
        actor.Stats.San = Math.Clamp(payload.Before.San, 0, 99);
        actor.Stats.Luck = Math.Clamp(payload.Before.Luck, 0, 99);
        actor.Gear.Conditions = [.. payload.Before.Conditions.Take(16)];
        actor.UpdatedAt = DateTimeOffset.UtcNow;

        var after = VitalsSnapshotOf(actor);
        db.JournalEvents.Add(new JournalEvent
        {
            CampaignId = e.CampaignId,
            Kind = JournalEvent.KindVitalsRestored,
            ActorId = actor.Id,
            AuthorId = byUserId,
            PayloadJson = JsonSerializer.Serialize(new VitalsPayload(
                actor.Id, actor.Name, "restored",
                Before: payload.After, After: after,
                SanLoss: null, SanOutcome: null, DamageApplied: null, Armor: null,
                MajorWound: false, InstantDeath: false,
                IntCheckRollId: null, TemporaryInsanityHours: null,
                RestoredEventId: e.Id), PayloadJson)
        });

        await db.SaveChangesAsync();
        await broadcaster.ActorChangedAsync(e.CampaignId, actor.Id, ActorChangeKind.Updated);
        await broadcaster.RollsChangedAsync(e.CampaignId);
        return null;
    }

    // ── Внутренняя кухня: бросок, удача, снимки ──

    private sealed record LuckContext(int LuckBalance, bool LuckEnabled);

    private async Task<LuckContext?> ResolveLuckContextAsync(
        AppDbContext db, Campaign campaign, Actor actor, string targetKey)
    {
        if (!campaign.Options.LuckEnabled) return null;
        if (targetKey.StartsWith("char:Luck", StringComparison.OrdinalIgnoreCase)) return null;
        return new LuckContext(actor.Stats.Luck, campaign.Options.LuckEnabled);
    }

    private DiceRoll PerformCheck(
        string actorName, string targetKey, string targetName, int targetValue, Difficulty difficulty,
        int bonusDice, int penaltyDice, string? reason, bool hidden,
        Guid? suggestionId = null, Guid? opposedGroupId = null, int? opposedSide = null,
        Guid? pushOfRollId = null, LuckContext? luckContext = null, int luckCommitment = 0,
        RollKind? kindOverride = null)
    {
        var roll = CheckRules.RollPercentile(SystemRandomSource.Shared, bonusDice, penaltyDice);
        var level = CheckRules.ResolveSuccess(targetValue, roll.Value);
        var kind = kindOverride ?? (targetKey.StartsWith("derived:", StringComparison.OrdinalIgnoreCase)
            ? RollKind.Characteristic
            : targetKey.StartsWith("char:", StringComparison.OrdinalIgnoreCase)
                ? (targetKey.EndsWith("Luck", StringComparison.OrdinalIgnoreCase) ? RollKind.Luck : RollKind.Characteristic)
                : RollKind.Skill);

        var result = new DiceRoll
        {
            ActorName = actorName,
            Kind = kind,
            TargetName = targetName,
            TargetKey = targetKey,
            TargetValue = targetValue,
            Difficulty = difficulty,
            BonusDice = bonusDice,
            PenaltyDice = penaltyDice,
            RolledValue = roll.Value,
            BreakdownJson = JsonSerializer.Serialize(
                new PercentileBreakdownDto(roll.UnitsDie, roll.TensCandidates, roll.ChosenTens, roll.Value), PayloadJson),
            SuccessLevelValue = level,
            Hidden = hidden,
            Reason = ClipOrNull(reason, 512),
            SuggestionId = suggestionId,
            OpposedGroupId = opposedGroupId,
            OpposedSide = opposedSide,
            PushOfRollId = pushOfRollId
        };

        // Трата Удачи до броска (ТЗ п. 4.6): при провале автоматически списывается ровно столько,
        // сколько нужно для обычного успеха — но не больше готовности игрока и не больше баланса актора.
        if (luckContext is not null && luckCommitment > 0 && level == SuccessLevel.Failure && !hidden)
        {
            var needed = CheckRules.LuckNeeded(roll.Value, targetValue);
            if (needed is > 0 && needed <= luckCommitment && needed <= luckContext.LuckBalance)
            {
                result.LuckSpent = needed.Value;
                result.SuccessLevelValue = SuccessLevel.Regular;
            }
        }

        return result;
    }

    /// <summary>Списание Удачи с актора + событие журнала для отката (ТЗ п. 2.8).</summary>
    private async Task ApplyLuckSpendAsync(
        AppDbContext db, Guid campaignId, Guid authorId, Guid actorId, string actorName, int amount)
    {
        var actor = await db.Actors.FirstAsync(a => a.Id == actorId);
        var before = VitalsSnapshotOf(actor);
        actor.Stats.Luck = Math.Max(0, actor.Stats.Luck - amount);
        actor.UpdatedAt = DateTimeOffset.UtcNow;
        var after = VitalsSnapshotOf(actor);

        db.JournalEvents.Add(new JournalEvent
        {
            CampaignId = campaignId,
            Kind = JournalEvent.KindVitals,
            ActorId = actor.Id,
            AuthorId = authorId,
            PayloadJson = JsonSerializer.Serialize(new VitalsPayload(
                actor.Id, actorName, "luck",
                Before: before, After: after,
                SanLoss: null, SanOutcome: null, DamageApplied: null, Armor: null,
                MajorWound: false, InstantDeath: false,
                IntCheckRollId: null, TemporaryInsanityHours: null,
                RestoredEventId: null), PayloadJson)
        });
    }

    private static JournalEvent JournalEventForRoll(Guid campaignId, Guid authorId, DiceRoll roll) => new()
    {
        CampaignId = campaignId,
        Kind = JournalEvent.KindRoll,
        ActorId = roll.ActorId,
        RollId = roll.Id,
        AuthorId = authorId
    };

    private static VitalsSnapshotPayload VitalsSnapshotOf(Actor actor) => new(
        actor.Stats.Hp,
        actor.Stats.Mp,
        actor.Stats.San,
        actor.Stats.Luck,
        actor.Gear.Conditions.Take(16).ToList());

    private static void AddUniqueCondition(List<string> conditions, string condition)
    {
        if (conditions.Count >= 16) return;
        if (!conditions.Contains(condition, StringComparer.OrdinalIgnoreCase))
        {
            conditions.Add(condition);
        }
    }

    private static void AddUniqueItem(List<string> items, string item)
    {
        if (items.Count >= 32) return;
        if (!items.Contains(item, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(item);
        }
    }

    private static RollDto ToRollDto(DiceRoll roll, string? authorName, bool isKeeper)
    {
        // Скрытый бросок (ТЗ п. 4.5): результат видит только Хранитель,
        // остальным уходит запись без чисел — «текстовое описание».
        PercentileBreakdownDto? percentile = null;
        string? formulaBreakdown = null;
        int rolled = roll.RolledValue;
        SuccessLevel? level = roll.SuccessLevelValue;
        int? sanLoss = roll.SanLossApplied;
        int? damage = roll.DamageApplied;
        int? targetValue = roll.TargetValue;
        int luckSpent = roll.LuckSpent;

        if (roll.Hidden && !isKeeper)
        {
            rolled = 0;
            level = null;
            percentile = null;
            formulaBreakdown = null;
            sanLoss = null;
            damage = null;
            targetValue = null;
            luckSpent = 0;
        }
        else if (roll.Kind is RollKind.Skill or RollKind.Characteristic or RollKind.Luck or RollKind.San)
        {
            percentile = TryDeserialize<PercentileBreakdownDto>(roll.BreakdownJson);
        }
        else
        {
            formulaBreakdown = TryDeserialize<FormulaBreakdownPayload>(roll.BreakdownJson)?.Breakdown;
        }

        var taskSuccess = level is not null && CheckRules.IsTaskSuccess(level.Value, roll.Difficulty);
        return new RollDto(
            roll.Id, roll.CampaignId, roll.AuthorId, authorName, roll.ActorId, roll.ActorName,
            roll.Kind.ToString(), roll.TargetName, targetValue, roll.Difficulty.ToString(),
            roll.BonusDice, roll.PenaltyDice, roll.Expression,
            rolled, percentile, formulaBreakdown,
            level?.ToString(), taskSuccess, roll.Hidden,
            luckSpent, roll.Pushed, roll.PushOfRollId, roll.OpposedGroupId, roll.OpposedSide,
            roll.Reason,
            roll.SuggestionId, sanLoss, roll.SanOutcomeValue == SanOutcome.None ? null : roll.SanOutcomeValue.ToString(),
            damage, roll.CreatedAt);
    }

    private static T? TryDeserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(json, PayloadJson);
        }
        catch
        {
            return null;
        }
    }

    private static string? ClipOrNull(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    // ── Полезные нагрузки журнала (JSON-колонки PayloadJson) ──

    public sealed record VitalsSnapshotPayload(int Hp, int Mp, int San, int Luck, IReadOnlyList<string> Conditions)
    {
        public VitalsSnapshotDto ToDto() => new(Hp, Mp, San, Luck, Conditions);
    }

    public sealed record VitalsPayload(
        Guid ActorId,
        string ActorName,
        string Cause,
        VitalsSnapshotPayload Before,
        VitalsSnapshotPayload After,
        int? SanLoss,
        string? SanOutcome,
        int? DamageApplied,
        int? Armor,
        bool MajorWound,
        bool InstantDeath,
        Guid? IntCheckRollId,
        int? TemporaryInsanityHours,
        Guid? RestoredEventId);

    public sealed record SuggestionPayload(Guid ActorId, string ActorName, string Action, string TargetName, string? Reason);

    public sealed record FormulaBreakdownPayload(string Breakdown);
}
