using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Domain.Rules;
using KeeperAssistant.Domain.Templates;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using Microsoft.AspNetCore.Antiforgery;
using System.Security.Claims;

namespace KeeperAssistant.Web.Endpoints;

/// <summary>
/// API акторов (ТЗ п. 1.4–1.8): список/деталь с очисткой по ролям, создание и правки,
/// клонирование, привязка сыщиков к игрокам, портреты и базовые шаблоны.
/// Изменяющие вызовы — POST с антифоргери-заголовком (единый SPA-паттерн Фазы 0).
///
/// Очистка по ролям (ТЗ п. 4.4): Хранитель видит лист целиком со скрытыми заметками;
/// привязанный игрок — лист без заметок Хранителя; другой игрок — лист, если Хранитель
/// его открыл (VisibleToPlayers) и разрешено настройкой кампании, иначе только карточку
/// с vitals; наблюдателю акторы не показываются вовсе.
/// </summary>
public static class ActorEndpoints
{
    public static IEndpointRouteBuilder MapActorEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").RequireAuthorization();

        // Базовые шаблоны акторов (для мастера создания, ТЗ п. 1.7).
        group.MapGet("/actor-templates", GetTemplatesAsync);

        // Акторы кампании.
        group.MapGet("/campaigns/{id:guid}/actors", ListAsync);
        group.MapPost("/campaigns/{id:guid}/actors", CreateAsync);

        // Операции над актором.
        group.MapGet("/actors/{id:guid}", GetAsync);
        group.MapPost("/actors/{id:guid}/update", UpdateAsync);
        group.MapPost("/actors/{id:guid}/clone", CloneAsync);
        group.MapPost("/actors/{id:guid}/delete", DeleteAsync);
        group.MapPost("/actors/{id:guid}/bind", BindAsync);
        group.MapPost("/actors/{id:guid}/portrait", UploadPortraitAsync);
        group.MapGet("/actors/{id:guid}/portrait", DownloadPortraitAsync);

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

    // ── Маппинг сущности → DTO ──

    private static ActorStatsDto ToStatsDto(ActorStats stats) => new(
        stats.Str, stats.Con, stats.Siz, stats.Dex, stats.App, stats.Int, stats.Pow, stats.Edu,
        stats.Hp, stats.Mp, stats.San, stats.Luck);

    private static ActorDerivedDto ToDerivedDto(ActorStats stats)
    {
        var (db, build) = DerivedRules.DamageBonusAndBuild(stats.Str, stats.Siz);
        return new ActorDerivedDto(
            DerivedRules.MaxHp(stats.Con, stats.Siz),
            DerivedRules.MaxMp(stats.Pow),
            DerivedRules.Dodge(stats.Dex),
            db,
            build,
            DerivedRules.MoveRate(stats.Str, stats.Siz, stats.Dex));
    }

    private static ActorGearDto ToGearDto(ActorGear gear) => new(
        gear.Weapons.Select(w => new WeaponEntryDto(w.Name, w.Damage, w.Range, w.Notes)).ToList(),
        gear.Equipment, gear.Abilities, gear.Spells, gear.Conditions, gear.Effects);

    private static ActorNarrativeDto ToNarrativeDto(ActorNarrative narrative) => new(
        narrative.Biography, narrative.Appearance, narrative.Ideology,
        narrative.SignificantPeople, narrative.MeaningfulLocations);

    private static ActorSummaryDto ToSummaryDto(Actor actor, Guid? callerId) => new(
        actor.Id,
        actor.Type.ToString(),
        actor.Name,
        actor.PlayerId,
        null,
        callerId is not null && actor.PlayerId == callerId,
        actor.VisibleToPlayers,
        actor.PlayerEditable,
        actor.PortraitPath is not null,
        ToStatsDto(actor.Stats),
        ToDerivedDto(actor.Stats),
        actor.Gear.Conditions,
        actor.UpdatedAt);

    private static IReadOnlyList<SkillEntryDto> ToSkillDtos(ActorSkills skills) =>
        skills.Entries.Select(s => new SkillEntryDto(s.Name, s.Value)).ToList();

    // ── Шаблоны ──

    private static IResult GetTemplatesAsync() =>
        Results.Json(ActorTemplates.All.Select(t => new ActorTemplateDto(
            t.Id, t.Title, t.Type.ToString(), t.Blurb)).ToList());

    // ── Список и деталь ──

    private static async Task<IResult> ListAsync(
        Guid id, ClaimsPrincipal user, ActorService actors, CampaignService campaigns)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var access = await campaigns.GetForUserAsync(id, userId.Value);
        if (access is null) return Error(404, "not_found");

        var list = await actors.ListForUserAsync(id, userId.Value);
        return Results.Json(list.Select(a => ToSummaryDto(a, userId)).ToList());
    }

    private static async Task<IResult> GetAsync(
        Guid id, ClaimsPrincipal user, ActorService actors, CampaignService campaigns, AuthService auth)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var found = await actors.GetForUserAsync(id, userId.Value);
        if (found is null) return Error(404, "not_found");

        var (actor, access) = found.Value;

        var campaignAccess = await campaigns.GetForUserAsync(actor.CampaignId, userId.Value);
        var shareSheets = campaignAccess is { } ca && ca.Campaign.Options.ShareSheetsBetweenPlayers;

        // Полный лист: Хранитель, свой сыщик, либо открытый лист при разрешённой настройке.
        var full = access == ActorAccess.Keeper
            || access == ActorAccess.Owner
            || (access == ActorAccess.Shared && shareSheets);

        var playerName = actor.PlayerId is { } pid
            ? (await auth.FindByIdAsync(pid))?.DisplayName
            : null;

        var permissions = new ActorPermissionsDto(
            CanEdit: access == ActorAccess.Keeper || (access == ActorAccess.Owner && actor.PlayerEditable),
            CanClone: access == ActorAccess.Keeper,
            CanDelete: access == ActorAccess.Keeper,
            CanBind: access == ActorAccess.Keeper);

        var detail = new ActorDetailDto(
            actor.Id, actor.CampaignId, actor.Type.ToString(), actor.Name,
            actor.PlayerId, playerName,
            actor.VisibleToPlayers,
            actor.PlayerEditable,
            actor.PortraitPath is not null,
            actor.SourceTemplate,
            ToStatsDto(actor.Stats),
            ToDerivedDto(actor.Stats),
            full ? ToSkillDtos(actor.Skills) : [],
            // Карточка vitals: состояния видны и без полного листа — игроки должны
            // видеть, что NPC ранен или безумен (ТЗ п. 4.4 «Синхронизация»).
            full ? ToGearDto(actor.Gear) : ToGearDto(new ActorGear { Conditions = actor.Gear.Conditions }),
            full ? ToNarrativeDto(actor.Narrative) : ToNarrativeDto(new ActorNarrative()),
            full ? actor.PlayerNotes : null,
            access == ActorAccess.Keeper ? actor.KeeperNotes : null,
            actor.CreatedAt, actor.UpdatedAt,
            permissions);

        return Results.Json(detail);
    }

    // ── Создание ──

    private static async Task<IResult> CreateAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors,
        IAntiforgery antiforgery, CreateActorRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var type = request.Type?.Trim() switch
        {
            "Pc" => ActorType.Pc,
            "Npc" => ActorType.Npc,
            "Monster" => ActorType.Monster,
            _ => (ActorType?)null
        };
        if (type is null) return Error(400, "invalid_type");

        ActorStats? stats = null;
        if (request.Stats is { } dto)
        {
            stats = new ActorStats
            {
                Str = dto.Str, Con = dto.Con, Siz = dto.Siz, Dex = dto.Dex,
                App = dto.App, Int = dto.Int, Pow = dto.Pow, Edu = dto.Edu,
                Hp = dto.Hp, Mp = dto.Mp, San = dto.San, Luck = dto.Luck
            };
        }

        var result = await actors.CreateAsync(id, userId.Value, type.Value, request.Name, request.TemplateId, request.PlayerUserId, stats);
        if (!result.Succeeded) return Error(result.ErrorCode == "forbidden" ? 403 : 400, result.ErrorCode!);

        return Results.Json(ToSummaryDto(result.Actor!, userId));
    }

    // ── Обновление ──

    private static async Task<IResult> UpdateAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors,
        IAntiforgery antiforgery, UpdateActorRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var input = new ActorUpdateInput
        {
            Name = request.Name,
            PlayerNotes = request.PlayerNotes,
            KeeperNotes = request.KeeperNotes,
            VisibleToPlayers = request.VisibleToPlayers,
            PlayerEditable = request.PlayerEditable
        };

        if (request.Stats is { } dto)
        {
            input.Stats = new ActorStats
            {
                Str = dto.Str, Con = dto.Con, Siz = dto.Siz, Dex = dto.Dex,
                App = dto.App, Int = dto.Int, Pow = dto.Pow, Edu = dto.Edu,
                Hp = dto.Hp, Mp = dto.Mp, San = dto.San, Luck = dto.Luck
            };
        }

        if (request.Skills is not null)
        {
            input.Skills = new ActorSkills
            {
                Entries = request.Skills
                    .Where(s => !string.IsNullOrWhiteSpace(s.Name) && s.Value is >= 0 and <= 999)
                    .Select(s => new ActorSkills.SkillEntry(Clip(s.Name, 128), s.Value))
                    .Take(128)
                    .ToList()
            };
        }

        if (request.Gear is { } gear)
        {
            input.Gear = new ActorGear
            {
                Weapons = gear.Weapons.Take(64).Select(w => new ActorGear.WeaponEntry(
                    Clip(w.Name, 128), Clip(w.Damage, 64), ClipOrNull(w.Range, 64), ClipOrNull(w.Notes, 256))).ToList(),
                Equipment = gear.Equipment.Take(64).Select(e => Clip(e, 256)).Where(e => e.Length > 0).ToList(),
                Abilities = gear.Abilities.Take(64).Select(e => Clip(e, 512)).Where(e => e.Length > 0).ToList(),
                Spells = gear.Spells.Take(64).Select(e => Clip(e, 256)).Where(e => e.Length > 0).ToList(),
                Conditions = gear.Conditions.Take(16).Select(e => Clip(e, 64)).Where(e => e.Length > 0).ToList(),
                Effects = gear.Effects.Take(32).Select(e => Clip(e, 512)).Where(e => e.Length > 0).ToList()
            };
        }

        if (request.Narrative is { } narrative)
        {
            input.Narrative = new ActorNarrative
            {
                Biography = ClipOrNull(narrative.Biography, 8192),
                Appearance = ClipOrNull(narrative.Appearance, 4096),
                Ideology = ClipOrNull(narrative.Ideology, 4096),
                SignificantPeople = ClipOrNull(narrative.SignificantPeople, 4096),
                MeaningfulLocations = ClipOrNull(narrative.MeaningfulLocations, 4096)
            };
        }

        var result = await actors.UpdateAsync(id, userId.Value, input);
        if (!result.Succeeded)
        {
            var status = result.ErrorCode switch
            {
                "forbidden" or "field_not_allowed" or "actor_locked" => 403,
                "not_found" => 404,
                _ => 400
            };
            return Error(status, result.ErrorCode!);
        }

        return Results.Json(new { ok = true });
    }

    // ── Клонирование, удаление, привязка ──

    private static async Task<IResult> CloneAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var clone = await actors.CloneAsync(id, userId.Value);
        return clone is not null
            ? Results.Json(ToSummaryDto(clone, userId))
            : Error(403, "forbidden");
    }

    private static async Task<IResult> DeleteAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors, CanvasService canvas,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var forUser = await actors.GetForUserAsync(id, userId.Value);
        if (forUser is null || forUser.Value.Access != ActorAccess.Keeper) return Error(403, "forbidden");

        // Токены актора на холсте и связи с ними уходят вместе с актором (Фаза 3).
        var removedCanvas = await canvas.DeleteTokensOfActorAsync(forUser.Value.Actor.CampaignId, id);
        if (removedCanvas.Count > 0)
        {
            await broadcaster.CanvasObjectsChangedAsync(forUser.Value.Actor.CampaignId, CanvasChangeKind.Delete, removedCanvas);
        }

        return await actors.DeleteAsync(id, userId.Value)
            ? Results.Json(new { ok = true })
            : Error(403, "forbidden");
    }

    private static async Task<IResult> BindAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors,
        IAntiforgery antiforgery, BindActorRequest request)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        return await actors.BindPlayerAsync(id, userId.Value, request.PlayerUserId)
            ? Results.Json(new { ok = true })
            : Error(400, "invalid_player");
    }

    // ── Портрет ──

    private static async Task<IResult> UploadPortraitAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors, IAntiforgery antiforgery)
    {
        var xsrfError = await ValidateAntiforgeryAsync(http, antiforgery);
        if (xsrfError is not null) return Error(400, xsrfError);

        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var file = form.Files.FirstOrDefault();
        if (file is null || file.Length == 0) return Error(400, "invalid_file");
        if (file.Length > ActorService.PortraitMaxBytes) return Error(400, "file_too_large");

        var contentType = file.ContentType?.ToLowerInvariant() ?? "";
        using var buffer = new MemoryStream();
        await using (var stream = file.OpenReadStream())
        {
            await stream.CopyToAsync(buffer, http.RequestAborted);
        }

        var ok = await actors.SavePortraitAsync(id, userId.Value, buffer.ToArray(), contentType);
        return ok ? Results.Json(new { ok = true }) : Error(400, "invalid_file");
    }

    private static async Task<IResult> DownloadPortraitAsync(
        HttpContext http, Guid id, ClaimsPrincipal user, ActorService actors)
    {
        var userId = GetUserId(user);
        if (userId is null) return Error(401, "unauthorized");

        var file = await actors.OpenPortraitForUserAsync(id, userId.Value);
        if (file is null) return Error(404, "not_found");

        await using var stream = file.Content;
        var bytes = new byte[file.Length];
        await stream.ReadExactlyAsync(bytes);

        http.Response.Headers.CacheControl = "private, max-age=60";
        return Results.Bytes(bytes, file.ContentType);
    }

    // ── Вспомогательные ──

    private static string Clip(string? value, int maxLength)
    {
        var trimmed = value?.Trim() ?? "";
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? ClipOrNull(string? value, int maxLength)
    {
        if (value is null) return null;
        var clipped = Clip(value, maxLength);
        return clipped.Length == 0 ? null : clipped;
    }
}
