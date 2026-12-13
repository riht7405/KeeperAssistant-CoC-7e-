using KeeperAssistant.Domain.Models;

namespace KeeperAssistant.Domain.Rules;

/// <summary>
/// Автопересчёт производных параметров по правилам «Зов Ктулху. Книга Хранителя» (7-я ред., ТЗ п. 1.4, 4.4).
/// Официальные обозначения издания (Hobby World): СИЛ, ВЫН, ТЕЛ, ЛВК, НАР, ИНТ, МОЩ, ОБР;
/// производные — ПЗ, ПМ, РАС, Уклонение, БкУ, Компл, СКО.
/// Чистые функции без состояния — покрываются юнит-тестами DerivedRulesTests.
/// </summary>
public static class DerivedRules
{
    /// <summary>Максимальные ПЗ: (ВЫН + ТЕЛ) / 10, округление вниз.</summary>
    public static int MaxHp(int con, int siz) => (con + siz) / 10;

    /// <summary>Максимальные ПМ: МОЩ / 5, округление вниз.</summary>
    public static int MaxMp(int pow) => pow / 5;

    /// <summary>
    /// Стартовый Рассудок при создании: РАС = МОЩ (правило издания: рассудок равен Мощи).
    /// Потолок 99 соответствует максимуму без знаний Мифов Ктулху (99 − Мифы Ктулху).
    /// </summary>
    public static int StartingSan(int pow) => Math.Min(99, pow);

    /// <summary>Базовое Уклонение: 1/2 ЛВК, округление вниз (лист персонажа: «Уклонение (1/2 ЛВК)»).</summary>
    public static int Dodge(int dex) => dex / 2;

    /// <summary>Бонус к урону (БкУ) и Комплекция из суммы СИЛ + ТЕЛ — таблица 7-й редакции.</summary>
    public static (string Db, int Build) DamageBonusAndBuild(int str, int siz)
    {
        var sum = str + siz;
        return sum switch
        {
            < 2 => ("–2", -2),            // вырожденный случай (0–1)
            <= 64 => ("–2", -2),
            <= 84 => ("–1", -1),
            <= 124 => ("0", 0),
            <= 164 => ("+1D4", 1),
            <= 204 => ("+1D6", 2),
            <= 284 => ("+2D6", 3),
            <= 364 => ("+3D6", 4),
            <= 444 => ("+4D6", 5),
            <= 524 => ("+5D6", 6),
            _ => ("+6D6", 7)
        };
    }

    /// <summary>
    /// Скорость передвижения (СКО) из сравнения СИЛ и ЛВК с ТЕЛ — правило 7-й редакции:
    /// обе характеристики ниже ТЕЛ — 7; одна выше — 8; обе выше — 9.
    /// </summary>
    public static int MoveRate(int str, int siz, int dex)
    {
        if (str > siz && dex > siz) return 9;
        if (str > siz || dex > siz) return 8;
        return 7;
    }

    /// <summary>
    /// Пересчёт текущих значений после изменения характеристик: максимум ПЗ/ПМ
    /// сдвигается, текущие значения зажимаются в новый диапазон. РАС и Удача от
    /// характеристик у созданного актора не зависят (списываются в игре).
    /// </summary>
    public static void RecalculateVitals(ActorStats stats)
    {
        var maxHp = MaxHp(stats.Con, stats.Siz);
        var maxMp = MaxMp(stats.Pow);

        stats.Hp = Math.Clamp(stats.Hp, 0, maxHp);
        stats.Mp = Math.Clamp(stats.Mp, 0, maxMp);
    }
}
