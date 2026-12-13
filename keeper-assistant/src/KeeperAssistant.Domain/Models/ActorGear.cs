namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Оружие, снаряжение, способности, заклинания, состояния и эффекты актора (ТЗ п. 4.4).
/// В Фазе 1 записи текстовые; в Фазе 2 (движок бросков) у оружия появится
/// структурированный урон. Хранится в JSON-колонке SQLite.
/// </summary>
public sealed class ActorGear
{
    public List<WeaponEntry> Weapons { get; set; } = [];

    public List<string> Equipment { get; set; } = [];

    /// <summary>Способности существа / особые умения персонажа.</summary>
    public List<string> Abilities { get; set; } = [];

    public List<string> Spells { get; set; } = [];

    /// <summary>Состояния: «ранен», «без сознания», «безумен», «под эффектом» и т.п.</summary>
    public List<string> Conditions { get; set; } = [];

    /// <summary>Действующие эффекты и пояснения к состояниям (потеря рассудка, проклятия).</summary>
    public List<string> Effects { get; set; } = [];

    public sealed record WeaponEntry(string Name, string Damage, string? Range = null, string? Notes = null);
}
