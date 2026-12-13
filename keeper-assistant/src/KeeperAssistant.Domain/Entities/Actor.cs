using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Актор — единая структура для сыщика (pc), NPC и монстра (ТЗ п. 4.4, Фаза 1.4).
/// Гибкие блоки данных (характеристики, навыки, снаряжение, повествование) хранятся
/// в JSON-колонках SQLite через EF Core ToJson — архитектурное решение №3 из
/// Architecture Review. Производные HP/MP/DB/Build/Move вычисляются из характеристик
/// (Domain.Rules.DerivedRules), в БД хранятся только текущие значения.
/// </summary>
public sealed class Actor
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    public ActorType Type { get; set; } = ActorType.Pc;

    /// <summary>Имя персонажа или сущности.</summary>
    public string Name { get; set; } = "";

    /// <summary>Привязка сыщика к игроку (ТЗ п. 1.8: привязка к акторам). Null — не привязан.</summary>
    public Guid? PlayerId { get; set; }

    public User? Player { get; set; }

    /// <summary>Характеристики и текущие HP/MP/SAN/Удача — JSON-колонка.</summary>
    public ActorStats Stats { get; set; } = new();

    /// <summary>Навыки «название → значение» — JSON-колонка.</summary>
    public ActorSkills Skills { get; set; } = new();

    /// <summary>Оружие, снаряжение, способности, заклинания, состояния, эффекты — JSON-колонка.</summary>
    public ActorGear Gear { get; set; } = new();

    /// <summary>Биография, внешность, убеждения, персоны, места — JSON-колонка.</summary>
    public ActorNarrative Narrative { get; set; } = new();

    /// <summary>Портрет: относительный путь в каталоге данных (uploads/actors/…).</summary>
    public string? PortraitPath { get; set; }

    /// <summary>Хранитель открыл лист другим игрокам (ТЗ п. 4.4: «чужие — если Хранитель открыл»).</summary>
    public bool VisibleToPlayers { get; set; }

    /// <summary>Игрок может сам править свой лист; иначе только Хранитель («Хранитель редактирует — игрок видит»).</summary>
    public bool PlayerEditable { get; set; } = true;

    /// <summary>Заметки Хранителя — скрытое поле, другим не передаётся никогда.</summary>
    public string? KeeperNotes { get; set; }

    /// <summary>Заметки игрока — видят Хранитель и привязанный игрок.</summary>
    public string? PlayerNotes { get; set; }

    /// <summary>Шаблон-источник, если актор создан из базового шаблона (ТЗ п. 1.7).</summary>
    public string? SourceTemplate { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
