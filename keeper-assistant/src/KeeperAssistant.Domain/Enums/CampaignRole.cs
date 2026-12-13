namespace KeeperAssistant.Domain.Enums;

/// <summary>Роль участника кампании.</summary>
public enum CampaignRole
{
    /// <summary>Хранитель тайных знаний — ведущий, полный доступ.</summary>
    Keeper = 1,

    /// <summary>Игрок — управляет своим сыщиком.</summary>
    Player = 2,

    /// <summary>Наблюдатель — только просмотр игрового экрана.</summary>
    Observer = 3
}
