using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Infrastructure.Persistence;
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
