using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Кампания — корневая сущность: набор связанных сессий с общим составом участников и материалами.
/// Гибкие настройки хранятся в JSON-колонке SQLite (архитектурное решение №3 из Architecture Review).
/// </summary>
public sealed class Campaign
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Сеттинг: «1920-е», «современность» или произвольная строка (в ТЗ п. 4.1).</summary>
    public string Setting { get; set; } = "1920-е";

    /// <summary>Хранитель — владелец кампании.</summary>
    public Guid OwnerId { get; set; }

    public User Owner { get; set; } = null!;

    /// <summary>Опциональный пароль доступа (PBKDF2); требуется при входе по ссылке-приглашению.</summary>
    public string? AccessPasswordHash { get; set; }

    public CampaignStatus Status { get; set; } = CampaignStatus.Active;

    /// <summary>Настройки кампании (редакция, смертность, удача, разрешения) — JSON-колонка.</summary>
    public CampaignOptions Options { get; set; } = new();

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<CampaignMember> Members { get; set; } = [];

    public List<CampaignInvite> Invites { get; set; } = [];

    /// <summary>Акторы кампании: сыщики, NPC, монстры (Фаза 1.4).</summary>
    public List<Actor> Actors { get; set; } = [];
}
