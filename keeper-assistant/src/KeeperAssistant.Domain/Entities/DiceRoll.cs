using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Rules;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Бросок (ТЗ п. 5: DiceRoll — кампания, автор, актор, навык, сложность, модификаторы,
/// выражение, результат, уровень успеха, публичность, последствия, время).
/// Броски выполняются на сервере (единая математика 7e), раскладка костей хранится
/// в BreakdownJson для отображения в интерфейсе.
/// </summary>
public sealed class DiceRoll
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    /// <summary>Автор броска (кто бросал: Хранитель или игрок).</summary>
    public Guid AuthorId { get; set; }

    public User Author { get; set; } = null!;

    /// <summary>Актор, от имени которого брошен бросок; null — свободный бросок.</summary>
    public Guid? ActorId { get; set; }

    public Actor? Actor { get; set; }

    /// <summary>Имя актора на момент броска — снимок: журнал живёт и после удаления актора.</summary>
    public string? ActorName { get; set; }

    public RollKind Kind { get; set; } = RollKind.Skill;

    /// <summary>Что проверялось: «Слуш», «СИЛ», «Уклонение», формула урона и т.п.</summary>
    public string? TargetName { get; set; }

    /// <summary>Машинный ключ цели («skill:Слуш», «char:Pow») — нужен повторным попыткам (pushed roll).</summary>
    public string? TargetKey { get; set; }

    /// <summary>Значение навыка/характеристики на момент броска (для журнала и отладки).</summary>
    public int? TargetValue { get; set; }

    /// <summary>Требуемый Хранителем уровень сложности.</summary>
    public Difficulty Difficulty { get; set; } = Difficulty.Regular;

    public int BonusDice { get; set; }

    public int PenaltyDice { get; set; }

    /// <summary>Формула (свободный бросок, урон, SAN-потеря «1/1d6»).</summary>
    public string? Expression { get; set; }

    /// <summary>Главный результат: выпавшее d100 или итог формулы.</summary>
    public int RolledValue { get; set; }

    /// <summary>Раскладка костей для интерфейса (JSON FormulaRollResult / PercentileRoll).</summary>
    public string? BreakdownJson { get; set; }

    /// <summary>Достигнутый уровень успеха (для d100-проверок).</summary>
    public SuccessLevel? SuccessLevelValue { get; set; }

    /// <summary>Скрытый бросок: результат видит только Хранитель (ТЗ п. 4.5).</summary>
    public bool Hidden { get; set; }

    /// <summary>Потрачено пунктов Удачи (перевод провала в обычный успех).</summary>
    public int LuckSpent { get; set; }

    /// <summary>Бросок с риском: повторная попытка после провала (последствия за провал).</summary>
    public bool Pushed { get; set; }

    /// <summary>Исходный бросок, если это повторная попытка (pushed roll).</summary>
    public Guid? PushOfRollId { get; set; }

    /// <summary>Группа встречного броска: два броска с одним значением сравниваются между собой.</summary>
    public Guid? OpposedGroupId { get; set; }

    /// <summary>Сторона встречного броска: 1 или 2.</summary>
    public int? OpposedSide { get; set; }

    /// <summary>Причина броска — попадает в журнал (ТЗ п. 4.5 «Контекстность»).</summary>
    public string? Reason { get; set; }

    /// <summary>Предложение броска, исполнением которого стал этот бросок.</summary>
    public Guid? SuggestionId { get; set; }

    /// <summary>Списано рассудка (проверка SAN).</summary>
    public int? SanLossApplied { get; set; }

    /// <summary>Итог психического состояния после потери (временное безумие и т.д.).</summary>
    public SanOutcome SanOutcomeValue { get; set; } = SanOutcome.None;

    /// <summary>Урон, применённый к цели (бросок урона).</summary>
    public int? DamageApplied { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
