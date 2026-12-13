using KeeperAssistant.Domain.Enums;

namespace KeeperAssistant.Domain.Entities;

/// <summary>Участие пользователя в кампании с конкретной ролью.</summary>
public sealed class CampaignMember
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    public Guid UserId { get; set; }

    public User User { get; set; } = null!;

    public CampaignRole Role { get; set; } = CampaignRole.Player;

    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
}
