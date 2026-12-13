namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Повествовательные поля актора (ТЗ п. 4.4): биография, внешность, убеждения,
/// важные персоны и места — для сыщиков; прочее — для NPC и монстров.
/// Хранится в JSON-колонке SQLite: состав полей дополняется без миграций.
/// </summary>
public sealed class ActorNarrative
{
    /// <summary>Биография.</summary>
    public string? Biography { get; set; }

    /// <summary>Описание внешности.</summary>
    public string? Appearance { get; set; }

    /// <summary>Идеология и убеждения.</summary>
    public string? Ideology { get; set; }

    /// <summary>Важные персоны и контакты.</summary>
    public string? SignificantPeople { get; set; }

    /// <summary>Важные места.</summary>
    public string? MeaningfulLocations { get; set; }
}
