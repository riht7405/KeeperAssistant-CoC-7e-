using KeeperAssistant.Domain.Enums;

namespace KeeperAssistant.Domain.Entities;

/// <summary>Жизненный цикл предложения броска (ТЗ п. 4.6).</summary>
public enum RollSuggestionStatus
{
    /// <summary>Ожидает броска игрока.</summary>
    Active = 1,

    /// <summary>Игрок бросил — результат в журнале.</summary>
    Completed = 2,

    /// <summary>Отменено или переиграно Хранителем.</summary>
    Cancelled = 3
}

/// <summary>Вид предложения (ТЗ п. 4.5–4.6): обычная проверка или проверка Рассудка.</summary>
public enum RollSuggestionKind
{
    /// <summary>Проверка навыка/характеристики: d100 против значения, сложность и модификаторы.</summary>
    Check = 1,

    /// <summary>Проверка Рассудка (глава 8): d100 против текущего РАС, потери «успех/провал»,
    /// ИНТ-проверка при тяжёлой потере, временное/неизлечимое безумие. Бонус-кубы и Удача
    /// к проверкам Рассудка не применяются.</summary>
    Sanity = 2
}

/// <summary>
/// Предложение броска (ТЗ п. 4.6): Хранитель задаёт условия (актор, навык/характеристика,
/// сложность, модификаторы, причина, публичность, срок), у игрока появляется карточка с
/// кнопкой «Бросить». TargetUserId = null — «кто первый»: бросить может игрок,
/// управляющий актором.
/// </summary>
public sealed class RollSuggestion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    /// <summary>Актор, от имени которого предлагается бросок.</summary>
    public Guid ActorId { get; set; }

    public Actor Actor { get; set; } = null!;

    /// <summary>Адресат (игрок, управляющий сыщиком); null — «кто первый».</summary>
    public Guid? TargetUserId { get; set; }

    public User? TargetUser { get; set; }

    /// <summary>Ключ цели: «skill:Слуш», «char:Pow», «derived:Dodge»; для SAN-предложения — «san».</summary>
    public string TargetKey { get; set; } = "";

    /// <summary>Вид предложения: обычная проверка или проверка Рассудка.</summary>
    public RollSuggestionKind Kind { get; set; } = RollSuggestionKind.Check;

    /// <summary>Потеря РАС при успехе проверки Рассудка («до черты»), например «1» или «0».</summary>
    public string SuccessLoss { get; set; } = "1";

    /// <summary>Потеря РАС при провале («после черты»), например «1d6»; крах — максимум.</summary>
    public string FailLoss { get; set; } = "1d6";

    /// <summary>Человекочитаемая цель («Слуш», «МОЩ»).</summary>
    public string TargetName { get; set; } = "";

    /// <summary>Значение цели, зафиксированное при создании (изменение условий — Хранителем).</summary>
    public int TargetValue { get; set; }

    public Difficulty Difficulty { get; set; } = Difficulty.Regular;

    public int BonusDice { get; set; }

    public int PenaltyDice { get; set; }

    /// <summary>Причина броска — показывается игроку и попадает в журнал.</summary>
    public string? Reason { get; set; }

    /// <summary>Скрытое предложение: результат видят Хранитель и бросивший игрок.</summary>
    public bool Hidden { get; set; }

    public RollSuggestionStatus Status { get; set; } = RollSuggestionStatus.Active;

    public Guid? RollId { get; set; }

    public DiceRoll? Roll { get; set; }

    /// <summary>Хранитель, создавший предложение.</summary>
    public Guid CreatedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Дедлайн: после срока бросить нельзя (ТЗ п. 4.6 «срок — до отмены / дедлайн»).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
}
