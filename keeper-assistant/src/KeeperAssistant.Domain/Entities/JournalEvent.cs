namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Событие журнала кампании (ТЗ п. 4.7, 5: JournalEvent — кампания, тип, ссылка на
/// сущность, данные, время). Броски, изменения состояний, выдача улик и показ сцен
/// складываются в единую хронологию. Полезная нагрузка — JSON-строка, состав полей
/// зависит от типа события (расширение без миграций — приём «JSON-колонок»).
/// </summary>
public sealed class JournalEvent
{
    /// <summary>Бросок завершён (ссылка на dice_rolls).</summary>
    public const string KindRoll = "roll";

    /// <summary>Изменение vitals актора (ПЗ/ПМ/РАС/Удача/состояния) — поддерживает откат.</summary>
    public const string KindVitals = "vitals";

    /// <summary>Восстановление vitals после отката (Фаза 2.8).</summary>
    public const string KindVitalsRestored = "vitalsRestored";

    /// <summary>Создано предложение броска.</summary>
    public const string KindSuggestion = "suggestion";

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    /// <summary>Тип события: KindRoll / KindVitals / KindVitalsRestored / KindSuggestion.</summary>
    public string Kind { get; set; } = KindRoll;

    public Guid? ActorId { get; set; }

    public Guid? RollId { get; set; }

    public Guid? SuggestionId { get; set; }

    /// <summary>Кто вызвал событие (автор броска / Хранитель).</summary>
    public Guid? AuthorId { get; set; }

    /// <summary>Данные события (JSON): снимки vitals, итог встречного броска и т.п.</summary>
    public string PayloadJson { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
