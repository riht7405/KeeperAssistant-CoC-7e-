using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace KeeperAssistant.Infrastructure.Services;

public sealed record InvitePrecheck(Campaign? Campaign, CampaignRole Role, bool NeedsPassword, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static InvitePrecheck Ok(Campaign campaign, CampaignRole role) => new(campaign, role, false, null);

    public static InvitePrecheck PasswordRequired(Campaign campaign, CampaignRole role) => new(campaign, role, true, null);

    public static InvitePrecheck Fail(string code) => new(null, CampaignRole.Player, false, code);
}

public sealed record JoinResult(Campaign? Campaign, CampaignRole Role, bool AlreadyMember, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static JoinResult Ok(Campaign campaign, CampaignRole role, bool alreadyMember) =>
        new(campaign, role, alreadyMember, null);

    public static JoinResult Fail(string code) => new(null, CampaignRole.Player, false, code);
}

public sealed record CreateInviteResult(CampaignInvite? Invite, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;

    public static CreateInviteResult Ok(CampaignInvite invite) => new(invite, null);

    public static CreateInviteResult Fail(string code) => new(null, code);
}

/// <summary>
/// Ссылки-приглашения в кампанию: простой режим входа игроков без регистрации (ТЗ п. 0.4).
/// Токен не угадываем (32 байта CSPRNG, Base64Url), срок ограничиваем, доступ отзываем.
/// </summary>
public sealed class InviteService(
    IDbContextFactory<AppDbContext> dbFactory,
    IPasswordHasher<User> passwordHasher,
    ILogger<InviteService> logger)
{
    /// <summary>43 символа Base64Url из 32 случайных байт.</summary>
    public static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>Проверка ссылки без создания записей: показывает форму входа или причину отказа.</summary>
    public async Task<InvitePrecheck> PrecheckAsync(string? token, string? accessPassword)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var invite = await FindInviteAsync(db, token);
        if (invite is null) return InvitePrecheck.Fail("invite_not_found");
        if (invite.Revoked) return InvitePrecheck.Fail("invite_revoked");
        if (invite.ExpiresAt is { } expiresAt && expiresAt < DateTimeOffset.UtcNow) return InvitePrecheck.Fail("invite_expired");
        if (invite.Campaign.Status != CampaignStatus.Active) return InvitePrecheck.Fail("campaign_inactive");

        if (invite.Campaign.AccessPasswordHash is not null)
        {
            if (string.IsNullOrEmpty(accessPassword)) return InvitePrecheck.PasswordRequired(invite.Campaign, invite.Role);
            if (passwordHasher.VerifyHashedPassword(new User(), invite.Campaign.AccessPasswordHash, accessPassword)
                == PasswordVerificationResult.Failed)
            {
                return InvitePrecheck.Fail("bad_password");
            }
        }

        return InvitePrecheck.Ok(invite.Campaign, invite.Role);
    }

    /// <summary>Вступление в кампанию по ссылке. Повторный вызов идемпотентен (возвращает уже существующее членство).</summary>
    public async Task<JoinResult> JoinAsync(Guid userId, string? token, string? accessPassword)
    {
        var precheck = await PrecheckAsync(token, accessPassword);
        if (!precheck.Succeeded) return JoinResult.Fail(precheck.ErrorCode!);

        await using var db = await dbFactory.CreateDbContextAsync();

        var campaignId = precheck.Campaign!.Id;
        var existing = await db.CampaignMembers
            .FirstOrDefaultAsync(m => m.CampaignId == campaignId && m.UserId == userId);

        if (existing is not null)
        {
            return JoinResult.Ok(precheck.Campaign!, existing.Role, true);
        }

        var member = new CampaignMember
        {
            CampaignId = campaignId,
            UserId = userId,
            Role = precheck.Role
        };
        db.CampaignMembers.Add(member);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Параллельный вход по той же ссылке: уникальный индекс (campaign_id, user_id).
            var role = await db.CampaignMembers
                .Where(m => m.CampaignId == campaignId && m.UserId == userId)
                .Select(m => m.Role)
                .FirstOrDefaultAsync();
            return JoinResult.Ok(precheck.Campaign!, role, true);
        }

        logger.LogInformation("Пользователь {UserId} вступил в кампанию {CampaignId} в роли {Role}",
            userId, campaignId, precheck.Role);
        return JoinResult.Ok(precheck.Campaign!, precheck.Role, false);
    }

    public async Task<CreateInviteResult> CreateAsync(Guid campaignId, Guid byUserId, CampaignRole role, int? expiresInDays)
    {
        if (role is not (CampaignRole.Player or CampaignRole.Observer)) return CreateInviteResult.Fail("invalid_role");

        await using var db = await dbFactory.CreateDbContextAsync();

        if (!await IsKeeperAsync(db, campaignId, byUserId)) return CreateInviteResult.Fail("forbidden");

        var invite = new CampaignInvite
        {
            CampaignId = campaignId,
            Token = GenerateToken(),
            Role = role,
            CreatedByUserId = byUserId,
            ExpiresAt = expiresInDays is > 0 ? DateTimeOffset.UtcNow.AddDays(expiresInDays.Value) : null
        };

        db.CampaignInvites.Add(invite);
        await db.SaveChangesAsync();

        return CreateInviteResult.Ok(invite);
    }

    public async Task<List<CampaignInvite>> ListActiveAsync(Guid campaignId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        if (!await IsKeeperAsync(db, campaignId, byUserId)) return [];

        var invites = await db.CampaignInvites
            .AsNoTracking()
            .Where(i => i.CampaignId == campaignId && !i.Revoked)
            .ToListAsync();

        return invites
            .OrderByDescending(i => i.CreatedAt)
            .ToList();
    }

    public async Task<bool> RevokeAsync(Guid campaignId, Guid inviteId, Guid byUserId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        if (!await IsKeeperAsync(db, campaignId, byUserId)) return false;

        var invite = await db.CampaignInvites
            .FirstOrDefaultAsync(i => i.Id == inviteId && i.CampaignId == campaignId);
        if (invite is null) return false;

        invite.Revoked = true;
        invite.RevokedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        logger.LogInformation("Отозвано приглашение {InviteId} в кампании {CampaignId}", inviteId, campaignId);
        return true;
    }

    private static async Task<CampaignInvite?> FindInviteAsync(AppDbContext db, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64) return null;
        return await db.CampaignInvites
            .AsNoTracking()
            .Include(i => i.Campaign)
            .FirstOrDefaultAsync(i => i.Token == token.Trim());
    }

    private static async Task<bool> IsKeeperAsync(AppDbContext db, Guid campaignId, Guid userId)
    {
        return await db.CampaignMembers.AnyAsync(m =>
            m.CampaignId == campaignId &&
            m.UserId == userId &&
            m.Role == CampaignRole.Keeper);
    }
}
