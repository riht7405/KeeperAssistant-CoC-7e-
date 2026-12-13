namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Характеристики и текущие значения производных параметров актора (ТЗ п. 4.4).
/// Обозначения — по официальному изданию «Зов Ктулху. Книга Хранителя» (Hobby World, 7-я ред.):
/// СИЛ, ВЫН, ТЕЛ, ЛВК, НАР, ИНТ, МОЩ, ОБР.
/// Хранится в JSON-колонке SQLite через EF Core ToJson (архитектурное решение №3 из
/// Architecture Review): характеристики актора не фиксированы схемой таблицы, а состав
/// гибких полей меняется без миграций. Максимальные ПЗ/ПМ, БкУ/Компл, Уклонение и СКО
/// вычисляются из характеристик на лету (DerivedRules) — в документе хранятся только текущие значения.
/// </summary>
public sealed class ActorStats
{
    // ── Характеристики (CoC 7e, Книга Хранителя) ──

    /// <summary>СИЛ — Сила (Strength).</summary>
    public int Str { get; set; }

    /// <summary>ВЫН — Выносливость (Constitution).</summary>
    public int Con { get; set; }

    /// <summary>ТЕЛ — Телосложение (Size).</summary>
    public int Siz { get; set; }

    /// <summary>ЛВК — Ловкость (Dexterity).</summary>
    public int Dex { get; set; }

    /// <summary>НАР — Наружность (Appearance).</summary>
    public int App { get; set; }

    /// <summary>ИНТ — Интеллект (Intelligence).</summary>
    public int Int { get; set; }

    /// <summary>МОЩ — Мощь (Power).</summary>
    public int Pow { get; set; }

    /// <summary>ОБР — Образование (Education).</summary>
    public int Edu { get; set; }

    // ── Текущие производные ──

    /// <summary>Текущие ПЗ (максимум = (ВЫН + ТЕЛ) / 10, DerivedRules).</summary>
    public int Hp { get; set; }

    /// <summary>Текущие ПМ (максимум = МОЩ / 5).</summary>
    public int Mp { get; set; }

    /// <summary>Текущий Рассудок (при создании РАС = МОЩ; у чудовищ не отслеживается — 0).</summary>
    public int San { get; set; }

    /// <summary>Текущая Удача (при создании бросается 3d6×5, ТЗ п. 4.4; у чудовищ не используется — 0).</summary>
    public int Luck { get; set; }
}
