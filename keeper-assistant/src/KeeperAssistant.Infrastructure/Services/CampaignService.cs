using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;
using KeeperAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Infrastructure.Services;

public sealed record CreateCampaignResult(Campaign? Campaign, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static CreateCampaignResult Ok(Campaign campaign) => new(campaign, null);

    public static CreateCampaignResult Fail(string code) => new(null, code);
}

/// <summary>Модель данных и логика кампаний (ТЗ п. 0.5). Полный CRUD-интерфейс — Фаза 1.1.</summary>
public sealed class CampaignService(
    IDbContextFactory<AppDbContext> dbFactory,
    IPasswordHasher<User> passwordHasher,
    ILogger<CampaignService> logger)
{
    public async Task<CreateCampaignResult> CreateAsync(
        Guid ownerId, string? name, string? description, string? setting)
    {
        name = name?.Trim();
        description = description?.Trim();
        setting = string.IsNullOrWhiteSpace(setting) ? "1920-е" : setting.Trim();

        if (string.IsNullOrWhiteSpace(name) || name.Length > 128) return CreateCampaignResult.Fail("invalid_name");
        if (description is { Length: > 2048 }) return CreateCampaignResult.Fail("invalid_description");
        if (setting.Length > 64) return CreateCampaignResult.Fail("invalid_setting");

        await using var db = await dbFactory.CreateDbContextAsync();

        var campaign = new Campaign
        {
            Name = name!,
            Description = string.IsNullOrEmpty(description) ? null : description,
            Setting = setting,
            OwnerId = ownerId
        };

        // Владелец автоматически становится Хранителем кампании.
        campaign.Members.Add(new CampaignMember { UserId = ownerId, Role = CampaignRole.Keeper });

        db.Campaigns.Add(campaign);
        await db.SaveChangesAsync();

        logger.LogInformation("Создана кампания {CampaignId} владельцем {UserId}", campaign.Id, ownerId);
        return CreateCampaignResult.Ok(campaign);
    }

    /// <summary>Все кампании пользователя с его ролью в каждой, новые сверху.</summary>
    /// <remarks>SQLite не умеет ORDER BY по DateTimeOffset — сортировка выполняется после выборки
    /// (объёмы Фазы 0 малы; при постраничном списке в Фазе 1+ отметки времени переводятся в long-эпоху).</remarks>
    public async Task<List<(Campaign Campaign, CampaignRole Role)>> ListForUserAsync(Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var members = await db.CampaignMembers
            .AsNoTracking()
            .Include(m => m.Campaign)
            .Where(m => m.UserId == userId)
            .ToListAsync();

        return members
            .Select(m => (m.Campaign, m.Role))
            .OrderByDescending(pair => pair.Item1.UpdatedAt)
            .ToList();
    }

    /// <summary>Кампания и роль пользователя в ней; null — пользователь не участник.</summary>
    public async Task<(Campaign Campaign, CampaignRole Role)?> GetForUserAsync(Guid campaignId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var member = await db.CampaignMembers
            .AsNoTracking()
            .Include(m => m.Campaign)
            .FirstOrDefaultAsync(m => m.CampaignId == campaignId && m.UserId == userId);

        return member is null ? null : (member.Campaign, member.Role);
    }

    public async Task<List<CampaignMember>> ListMembersAsync(Guid campaignId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var members = await db.CampaignMembers
            .AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.CampaignId == campaignId)
            .ToListAsync();

        return members
            .OrderBy(m => m.Role)
            .ThenBy(m => m.JoinedAt)
            .ToList();
    }

    /// <summary>Архивация/восстановление — только Хранитель-владелец.</summary>
    public async Task<bool> SetStatusAsync(Guid campaignId, Guid userId, CampaignStatus status)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == campaignId);
        if (campaign is null || campaign.OwnerId != userId) return false;

        campaign.Status = status;
        campaign.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return true;
    }

    // ── Редактирование (ТЗ п. 1.1: создание, редактирование, архивация; п. 4.1: настройки) ──

    /// <summary>Редактирование кампании Хранителем: название, описание, сеттинг, настройки (Options),
    /// пароль доступа (ТЗ п. 1.1, 4.1). Пароль: null — не менять; пустая строка — снять;
    /// непустая строка — установить (хеш PBKDF2, проверяется при входе по ссылке-приглашению).</summary>
    public async Task<(Campaign? Campaign, string? ErrorCode)> UpdateAsync(
        Guid campaignId, Guid byUserId, string? name, string? description, string? setting,
        CampaignOptions? options, string? accessPassword = null)
    {
        name = name?.Trim();
        description = description?.Trim();
        setting = setting?.Trim();
        accessPassword = accessPassword is null ? null : accessPassword.Trim();

        if (name is not null && (string.IsNullOrWhiteSpace(name) || name.Length > 128))
        {
            return (null, "invalid_name");
        }
        if (description is not null && description.Length > 2048) return (null, "invalid_description");
        if (setting is not null && (string.IsNullOrWhiteSpace(setting) || setting.Length > 64))
        {
            return (null, "invalid_setting");
        }
        if (accessPassword is { Length: > 128 }) return (null, "invalid_password");
        if (options is not null)
        {
            options.Normalize();
            var optionsError = options.Validate();
            if (optionsError is not null) return (null, optionsError);
        }

        await using var db = await dbFactory.CreateDbContextAsync();

        var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == campaignId);
        if (campaign is null || campaign.OwnerId != byUserId) return (null, "forbidden");

        if (name is not null) campaign.Name = name;
        if (description is not null) campaign.Description = description.Length == 0 ? null : description;
        if (setting is not null) campaign.Setting = setting;
        if (options is not null) campaign.Options = options;
        if (accessPassword is not null)
        {
            campaign.AccessPasswordHash = accessPassword.Length == 0
                ? null
                : passwordHasher.HashPassword(new User(), accessPassword);
        }

        campaign.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        logger.LogInformation("Отредактирована кампания {CampaignId} пользователем {UserId}", campaignId, byUserId);
        return (campaign, null);
    }

    /// <summary>Акторы кампании по списку идентификаторов (карточки предложений бросков, Фаза 2).</summary>
    public async Task<List<Actor>> ListActorsByIdsAsync(Guid campaignId, IReadOnlyList<Guid> actorIds)
    {
        if (actorIds.Count == 0) return [];

        await using var db = await dbFactory.CreateDbContextAsync();

        var actors = await db.Actors.AsNoTracking()
            .Where(a => a.CampaignId == campaignId && actorIds.Contains(a.Id))
            .ToListAsync();

        return actors.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Проверка роли Хранителя в кампании — общий предикат прав (ActorService, InviteService).</summary>
    public static async Task<bool> IsKeeperAsync(AppDbContext db, Guid campaignId, Guid userId)
    {
        return await db.CampaignMembers.AnyAsync(m =>
            m.CampaignId == campaignId &&
            m.UserId == userId &&
            m.Role == CampaignRole.Keeper);
    }

    /// <summary>Удаление кампании вместе с участниками и приглашениями (каскад).</summary>
    public async Task<bool> DeleteAsync(Guid campaignId, Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var campaign = await db.Campaigns.FirstOrDefaultAsync(c => c.Id == campaignId);
        if (campaign is null || campaign.OwnerId != userId) return false;

        db.Campaigns.Remove(campaign);
        await db.SaveChangesAsync();

        logger.LogInformation("Удалена кампания {CampaignId} пользователем {UserId}", campaignId, userId);
        return true;
    }
}
