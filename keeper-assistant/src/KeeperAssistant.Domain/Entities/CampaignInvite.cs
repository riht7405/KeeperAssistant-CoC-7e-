using KeeperAssistant.Domain.Enums;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Ссылка-приглашение в кампанию (простой режим входа игроков, ТЗ п. 0.4 и п. 8.2).
/// Токен — 32 случайных байта в Base64Url (43 символа): ссылка не угадываемая и отзываемая.
/// </summary>
public sealed class CampaignInvite
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    /// <summary>Секретная часть ссылки /join/&lt;token&gt;.</summary>
    public string Token { get; set; } = "";

    /// <summary>Роль, с которой пользователь войдёт в кампанию.</summary>
    public CampaignRole Role { get; set; } = CampaignRole.Player;

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>null — без ограничения срока.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public bool Revoked { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
