namespace KeeperAssistant.Domain.Enums;

/// <summary>Жизненный цикл кампании.</summary>
public enum CampaignStatus
{
    /// <summary>Активная кампания.</summary>
    Active = 1,

    /// <summary>Заархивированная кампания (скрыта из основного списка, join по приглашению недоступен).</summary>
    Archived = 2
}
