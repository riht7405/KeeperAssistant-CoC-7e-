namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Навыки актора — произвольный список «название → значение» без жёсткой схемы (ТЗ п. 4.4).
/// JSON-колонка SQLite: точечные фильтры при необходимости выполняются через json_extract.
/// </summary>
public sealed class ActorSkills
{
    /// <summary>Порядок сохраняется — лист показывается так, как заполнил Хранитель.</summary>
    public List<SkillEntry> Entries { get; set; } = [];

    public sealed record SkillEntry(string Name, int Value);
}
