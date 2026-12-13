using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Domain.Rules;
using KeeperAssistant.Domain.Templates;
using KeeperAssistant.Infrastructure.Files;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Infrastructure.Services;

public sealed record CreateActorResult(Actor? Actor, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static CreateActorResult Ok(Actor actor) => new(actor, null);

    public static CreateActorResult Fail(string code) => new(null, code);
}

public sealed record UpdateActorResult(Actor? Actor, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static UpdateActorResult Ok(Actor actor) => new(actor, null);

    public static UpdateActorResult Fail(string code) => new(null, code);
}

/// <summary>Кто и что может делать с актором (ТЗ п. 1.8, 4.4: разграничение доступа).</summary>
public enum ActorAccess
{
    /// <summary>Хранитель кампании: полный доступ ко всем акторам.</summary>
    Keeper = 1,

    /// <summary>Привязанный игрок: свой сыщик (без заметок Хранителя).</summary>
    Owner = 2,

    /// <summary>Другой игрок: лист открыт Хранителем (VisibleToPlayers) — только просмотр.</summary>
    Shared = 3,

    /// <summary>Нет доступа (наблюдатель, чужой закрытый актор).</summary>
    None = 4
}

/// <summary>Поля обновления актора. null — поле не изменяется.</summary>
public sealed class ActorUpdateInput
{
    public string? Name { get; set; }

    /// <summary>Характеристики и текущие vitals (целиком, сервер пересчитает производные).</summary>
    public ActorStats? Stats { get; set; }

    public ActorSkills? Skills { get; set; }

    public ActorGear? Gear { get; set; }

    public ActorNarrative? Narrative { get; set; }

    public string? PlayerNotes { get; set; }

    public string? KeeperNotes { get; set; }

    public bool? VisibleToPlayers { get; set; }

    public bool? PlayerEditable { get; set; }
}

/// <summary>
/// Модель и логика акторов (ТЗ п. 1.4–1.8, 4.4): CRUD с автопересчётом производных,
/// клонирование, базовые шаблоны, привязка сыщиков к игрокам и разграничение доступа.
/// Хранитель видит листы всех; игрок — свой (и чужие, если Хранитель открыл);
/// наблюдатель не видит акторов вовсе (ТЗ п. 3: только игровой экран).
/// </summary>
public sealed class ActorService(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorFileStore files,
    IRealtimeBroadcaster broadcaster,
    ILogger<ActorService> logger)
{
    public const int PortraitMaxBytes = 2 * 1024 * 1024;
    private static readonly string[] PortraitAllowedTypes = ["image/png", "image/jpeg", "image/webp", "image/gif"];

    // ── Доступ ──

    /// <summary>Роль вызывающего в кампании актора; null — не участник.</summary>
    public async Task<CampaignRole?> ResolveRoleAsync(Guid actorId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var query = from actor in db.Actors
                    join member in db.CampaignMembers
                        on actor.CampaignId equals member.CampaignId
                    where actor.Id == actorId && member.UserId == userId
                    select (CampaignRole?)member.Role;

        return await query.FirstOrDefaultAsync();
    }

    /// <summary>
    /// Уровень доступа к актору: Хранитель / свой сыщик / открытый лист / нет доступа.
    /// </summary>
    public ActorAccess ComputeAccess(CampaignRole role, Actor actor, Guid userId) => role switch
    {
        CampaignRole.Keeper => ActorAccess.Keeper,
        CampaignRole.Player when actor.PlayerId == userId => ActorAccess.Owner,
        CampaignRole.Player when actor.VisibleToPlayers => ActorAccess.Shared,
        _ => ActorAccess.None
    };

    /// <summary>Акторы, доступные вызывающему: Хранителю — все, игроку — свой и открытые, наблюдателю — ни один.</summary>
    public async Task<List<Actor>> ListForUserAsync(Guid campaignId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == campaignId && m.UserId == userId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();

        if (role is null || role == CampaignRole.Observer) return [];

        var query = db.Actors.AsNoTracking().Where(a => a.CampaignId == campaignId);
        if (role != CampaignRole.Keeper)
        {
            query = query.Where(a => a.PlayerId == userId || a.VisibleToPlayers);
        }

        var actors = await query.ToListAsync();
        return actors
            .OrderBy(a => a.Type)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Актор + уровень доступа вызывающего; None — актор не существует или закрыт.</summary>
    public async Task<(Actor Actor, ActorAccess Access)?> GetForUserAsync(Guid actorId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return null;

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == actor.CampaignId && m.UserId == userId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();

        if (role is null) return null;

        var access = ComputeAccess(role.Value, actor, userId);
        return access == ActorAccess.None ? null : (actor, access);
    }

    // ── Создание (Хранитель; ТЗ п. 4.4: ручное создание + базовые шаблоны) ──

    public async Task<CreateActorResult> CreateAsync(
        Guid campaignId, Guid byUserId, ActorType type, string? name,
        string? templateId, Guid? playerUserId, ActorStats? stats)
    {
        name = name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return CreateActorResult.Fail("invalid_name");

        await using var db = await dbFactory.CreateDbContextAsync();

        if (!await CampaignService.IsKeeperAsync(db, campaignId, byUserId)) return CreateActorResult.Fail("forbidden");

        // Привязка возможна только к участнику кампании (ТЗ п. 1.8).
        if (playerUserId is { } target)
        {
            if (type != ActorType.Pc) return CreateActorResult.Fail("invalid_player");
            if (!await db.CampaignMembers.AnyAsync(m => m.CampaignId == campaignId && m.UserId == target))
            {
                return CreateActorResult.Fail("invalid_player");
            }
        }

        var actor = new Actor
        {
            CampaignId = campaignId,
            Type = type,
            Name = name!,
            PlayerId = playerUserId
        };

        var template = ActorTemplates.Find(templateId);
        if (template is not null)
        {
            actor.SourceTemplate = template.Id;
            actor.Stats = CloneStats(template.Stats);
            actor.Skills = new ActorSkills { Entries = [.. template.Skills.Select(s => new ActorSkills.SkillEntry(s.Name, s.Value))] };
            actor.Gear = CloneGear(template.Gear);
            if (!template.LuckEnabled) actor.Stats.Luck = 0;
        }

        if (stats is not null)
        {
            NormalizeStats(stats);
            actor.Stats = stats;
        }

        RecalculateOnCreate(actor);

        db.Actors.Add(actor);
        await db.SaveChangesAsync();

        logger.LogInformation("Создан актор {ActorId} ({Type}) в кампании {CampaignId}", actor.Id, type, campaignId);
        await broadcaster.ActorChangedAsync(campaignId, actor.Id, ActorChangeKind.Created);
        return CreateActorResult.Ok(actor);
    }

    // ── Обновление (Хранитель — всё; свой сыщик — лист, если PlayerEditable) ──

    public async Task<UpdateActorResult> UpdateAsync(Guid actorId, Guid byUserId, ActorUpdateInput input)
    {
        // Предварительная валидация строк — до обращения к БД.
        var nameError = ValidateName(input.Name);
        if (nameError is not null) return UpdateActorResult.Fail(nameError);
        if (input.PlayerNotes is { Length: > 8192 } || input.KeeperNotes is { Length: > 8192 })
        {
            return UpdateActorResult.Fail("invalid_notes");
        }

        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return UpdateActorResult.Fail("not_found");

        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == actor.CampaignId && m.UserId == byUserId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();
        if (role is null) return UpdateActorResult.Fail("not_found");

        var access = ComputeAccess(role.Value, actor, byUserId);

        var touched = false;

        if (access == ActorAccess.Keeper)
        {
            touched |= ApplyKeeperFields(actor, input);

            if (touched)
            {
                DerivedRules.RecalculateVitals(actor.Stats);
                actor.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
                await broadcaster.ActorChangedAsync(actor.CampaignId, actor.Id, ActorChangeKind.Updated);
            }

            return UpdateActorResult.Ok(actor);
        }

        if (access == ActorAccess.Owner)
        {
            if (!actor.PlayerEditable) return UpdateActorResult.Fail("actor_locked");

            // Hidden-поля и флаги — только Хранитель (ТЗ п. 4.4: «Скрытые поля (только Хранитель)»).
            if (input.KeeperNotes is not null || input.VisibleToPlayers is not null || input.PlayerEditable is not null)
            {
                return UpdateActorResult.Fail("field_not_allowed");
            }

            touched |= ApplySharedFields(actor, input);

            if (touched)
            {
                DerivedRules.RecalculateVitals(actor.Stats);
                actor.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
                await broadcaster.ActorChangedAsync(actor.CampaignId, actor.Id, ActorChangeKind.Updated);
            }

            return UpdateActorResult.Ok(actor);
        }

        return UpdateActorResult.Fail("forbidden");
    }

    // ── Клонирование (ТЗ п. 1.7: клонирование любого актора) ──

    public async Task<Actor?> CloneAsync(Guid actorId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return null;

        if (!await CampaignService.IsKeeperAsync(db, actor.CampaignId, byUserId)) return null;

        var clone = new Actor
        {
            CampaignId = actor.CampaignId,
            Type = actor.Type,
            Name = Truncate($"{actor.Name} (копия)", 128),
            // Привязка и портрет не копируются: клон не принадлежит игроку-оригинала.
            PlayerId = null,
            Stats = CloneStats(actor.Stats),
            Skills = new ActorSkills { Entries = [.. actor.Skills.Entries] },
            Gear = new ActorGear
            {
                Weapons = [.. actor.Gear.Weapons],
                Equipment = [.. actor.Gear.Equipment],
                Abilities = [.. actor.Gear.Abilities],
                Spells = [.. actor.Gear.Spells],
                Conditions = [.. actor.Gear.Conditions],
                Effects = [.. actor.Gear.Effects]
            },
            Narrative = new ActorNarrative
            {
                Biography = actor.Narrative.Biography,
                Appearance = actor.Narrative.Appearance,
                Ideology = actor.Narrative.Ideology,
                SignificantPeople = actor.Narrative.SignificantPeople,
                MeaningfulLocations = actor.Narrative.MeaningfulLocations
            },
            VisibleToPlayers = actor.VisibleToPlayers,
            PlayerEditable = actor.PlayerEditable,
            KeeperNotes = actor.KeeperNotes,
            PlayerNotes = actor.PlayerNotes,
            SourceTemplate = actor.SourceTemplate
        };

        db.Actors.Add(clone);
        await db.SaveChangesAsync();

        logger.LogInformation("Актор {SourceActorId} склонирован в {CloneId}", actor.Id, clone.Id);
        await broadcaster.ActorChangedAsync(actor.CampaignId, clone.Id, ActorChangeKind.Created);
        return clone;
    }

    // ── Удаление (Хранитель) ──

    public async Task<bool> DeleteAsync(Guid actorId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return false;

        if (!await CampaignService.IsKeeperAsync(db, actor.CampaignId, byUserId)) return false;

        var campaignId = actor.CampaignId;
        files.DeleteActorPortrait(actor.PortraitPath);
        db.Actors.Remove(actor);
        await db.SaveChangesAsync();

        logger.LogInformation("Удалён актор {ActorId} из кампании {CampaignId}", actorId, campaignId);
        await broadcaster.ActorChangedAsync(campaignId, actorId, ActorChangeKind.Deleted);
        return true;
    }

    // ── Привязка сыщика к игроку (ТЗ п. 1.8) ──

    public async Task<bool> BindPlayerAsync(Guid actorId, Guid byUserId, Guid? playerUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return false;

        if (!await CampaignService.IsKeeperAsync(db, actor.CampaignId, byUserId)) return false;
        if (actor.Type != ActorType.Pc) return false;

        if (playerUserId is { } target)
        {
            if (!await db.CampaignMembers.AnyAsync(m => m.CampaignId == actor.CampaignId && m.UserId == target))
            {
                return false;
            }
        }

        actor.PlayerId = playerUserId;
        actor.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        logger.LogInformation("Актор {ActorId} привязан к игроку {PlayerUserId}", actorId, playerUserId);
        await broadcaster.ActorChangedAsync(actor.CampaignId, actorId, ActorChangeKind.Updated);
        return true;
    }

    // ── Портрет (Хранитель или привязанный игрок; ТЗ п. 1.5) ──

    public async Task<bool> SavePortraitAsync(Guid actorId, Guid byUserId, byte[] content, string contentType)
    {
        if (content.Length is 0 or > PortraitMaxBytes) return false;
        if (!PortraitAllowedTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase)) return false;

        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return false;

        var access = await ComputeAccessAsync(db, actor, byUserId);
        if (access is not (ActorAccess.Keeper or ActorAccess.Owner)) return false;

        var relativePath = await files.SaveActorPortraitAsync(actorId, content, contentType);
        actor.PortraitPath = relativePath;
        actor.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        await broadcaster.ActorChangedAsync(actor.CampaignId, actorId, ActorChangeKind.Updated);
        return true;
    }

    /// <summary>Портрет актора на чтение; доступ по тем же правилам, что и на лист.</summary>
    public async Task<ActorPortraitFile?> OpenPortraitForUserAsync(Guid actorId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var actor = await db.Actors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actorId);
        if (actor is null) return null;

        var access = await ComputeAccessAsync(db, actor, userId);
        return access == ActorAccess.None ? null : files.OpenActorPortrait(actor.PortraitPath);
    }

    private async Task<ActorAccess> ComputeAccessAsync(AppDbContext db, Actor actor, Guid userId)
    {
        var role = await db.CampaignMembers
            .Where(m => m.CampaignId == actor.CampaignId && m.UserId == userId)
            .Select(m => (CampaignRole?)m.Role)
            .FirstOrDefaultAsync();

        return role is null ? ActorAccess.None : ComputeAccess(role.Value, actor, userId);
    }

    // ── Вспомогательные ──

    private static string? ValidateName(string? name)
    {
        if (name is null) return null; // поле не изменяется
        var trimmed = name.Trim();
        return string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 128 ? "invalid_name" : null;
    }

    /// <summary>Поля, доступные Хранителю: весь лист, флаги и скрытые заметки.</summary>
    private static bool ApplyKeeperFields(Actor actor, ActorUpdateInput input)
    {
        var touched = false;

        if (input.Name is not null) { actor.Name = input.Name.Trim(); touched = true; }
        if (input.Stats is not null)
        {
            NormalizeStats(input.Stats);
            actor.Stats = input.Stats;
            touched = true;
        }
        if (input.Skills is not null) { actor.Skills = input.Skills; touched = true; }
        if (input.Gear is not null) { actor.Gear = input.Gear; touched = true; }
        if (input.Narrative is not null) { actor.Narrative = input.Narrative; touched = true; }
        if (input.PlayerNotes is not null) { actor.PlayerNotes = EmptyToNull(input.PlayerNotes); touched = true; }
        if (input.KeeperNotes is not null) { actor.KeeperNotes = EmptyToNull(input.KeeperNotes); touched = true; }
        if (input.VisibleToPlayers is { } visible) { actor.VisibleToPlayers = visible; touched = true; }
        if (input.PlayerEditable is { } editable) { actor.PlayerEditable = editable; touched = true; }

        return touched;
    }

    /// <summary>Поля, доступные привязанному игроку: лист и свои заметки, без скрытых полей.</summary>
    private static bool ApplySharedFields(Actor actor, ActorUpdateInput input)
    {
        var touched = false;

        if (input.Name is not null) { actor.Name = input.Name.Trim(); touched = true; }
        if (input.Stats is not null)
        {
            NormalizeStats(input.Stats);
            actor.Stats = input.Stats;
            touched = true;
        }
        if (input.Skills is not null) { actor.Skills = input.Skills; touched = true; }
        if (input.Gear is not null) { actor.Gear = input.Gear; touched = true; }
        if (input.Narrative is not null) { actor.Narrative = input.Narrative; touched = true; }
        if (input.PlayerNotes is not null) { actor.PlayerNotes = EmptyToNull(input.PlayerNotes); touched = true; }

        return touched;
    }

    private static string? EmptyToNull(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static void RecalculateOnCreate(Actor actor)
    {
        var maxHp = DerivedRules.MaxHp(actor.Stats.Con, actor.Stats.Siz);
        var maxMp = DerivedRules.MaxMp(actor.Stats.Pow);
        actor.Stats.Hp = actor.Stats.Hp <= 0 ? maxHp : Math.Clamp(actor.Stats.Hp, 0, maxHp);
        actor.Stats.Mp = actor.Stats.Mp <= 0 ? maxMp : Math.Clamp(actor.Stats.Mp, 0, maxMp);
        // РАС = МОЩ при создании (Книга Хранителя); у чудовищ рассудок не отслеживается («РАС –»).
        if (actor.Stats.San <= 0 && actor.Type != ActorType.Monster)
        {
            actor.Stats.San = DerivedRules.StartingSan(actor.Stats.Pow);
        }
    }

    /// <summary>Санитарная граница характеристик (0–999): защита от мусора из клиента.</summary>
    private static void NormalizeStats(ActorStats stats)
    {
        stats.Str = Math.Clamp(stats.Str, 0, 999);
        stats.Con = Math.Clamp(stats.Con, 0, 999);
        stats.Siz = Math.Clamp(stats.Siz, 0, 999);
        stats.Dex = Math.Clamp(stats.Dex, 0, 999);
        stats.App = Math.Clamp(stats.App, 0, 999);
        stats.Int = Math.Clamp(stats.Int, 0, 999);
        stats.Pow = Math.Clamp(stats.Pow, 0, 999);
        stats.Edu = Math.Clamp(stats.Edu, 0, 999);
        stats.Hp = Math.Max(0, stats.Hp);
        stats.Mp = Math.Max(0, stats.Mp);
        stats.San = Math.Clamp(stats.San, 0, 99);
        stats.Luck = Math.Clamp(stats.Luck, 0, 99);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static ActorStats CloneStats(ActorStats source) => new()
    {
        Str = source.Str, Con = source.Con, Siz = source.Siz, Dex = source.Dex,
        App = source.App, Int = source.Int, Pow = source.Pow, Edu = source.Edu,
        Hp = source.Hp, Mp = source.Mp, San = source.San, Luck = source.Luck
    };

    private static ActorGear CloneGear(ActorGear source) => new()
    {
        Weapons = [.. source.Weapons],
        Equipment = [.. source.Equipment],
        Abilities = [.. source.Abilities],
        Spells = [.. source.Spells],
        Conditions = [.. source.Conditions],
        Effects = [.. source.Effects]
    };
}
