using KeeperAssistant.Domain.Dice;
using KeeperAssistant.Domain.Enums;

namespace KeeperAssistant.Domain.Rules;

/// <summary>Уровень успеха проверки навыка/характеристики (глава 5 Книги Хранителя).</summary>
public enum SuccessLevel
{
    /// <summary>01 — критический успех (лучше чрезвычайного).</summary>
    Critical = 1,

    /// <summary>≤ 1/5 значения — чрезвычайный успех.</summary>
    Extreme = 2,

    /// <summary>≤ 1/2 значения — трудный успех.</summary>
    Hard = 3,

    /// <summary>≤ полного значения — обычный успех.</summary>
    Regular = 4,

    /// <summary>Больше значения (но не крах) — провал.</summary>
    Failure = 5,

    /// <summary>100 (или 96–100 при значении меньше 50) — крах.</summary>
    Fumble = 6
}

/// <summary>Результат броска d100 с бонусными/штрафными костями (глава 5).</summary>
public sealed record PercentileRoll(
    int Value,
    int UnitsDie,
    IReadOnlyList<int> TensCandidates,
    int ChosenTens,
    int NetBonusDice)
{
    /// <summary>Бонусных кубов больше штрафных — выбор лучшей (меньшей) десятки.</summary>
    public bool IsBonus => NetBonusDice > 0;

    /// <summary>Штрафных кубов больше бонусных — выбор худшей (большей) десятки.</summary>
    public bool IsPenalty => NetBonusDice < 0;
}

/// <summary>Исход встречной проверки (глава 5: сравнение уровней, ничья — по значению навыка).</summary>
public sealed record OpposedOutcome(SuccessLevel LevelA, SuccessLevel LevelB, int WinnerSide, bool Draw);

/// <summary>
/// Математика проверок «Зова Ктулху», 7-я редакция — по главе 5 «Игровая система»
/// и главе 8 «Рассудок» Книги Хранителя. Чистые функции без состояния
/// (покрываются юнит-тестами CheckRulesTests).
/// </summary>
public static class CheckRules
{
    /// <summary>Половина значения — округление вниз (памятка «Половины и пятые части»).</summary>
    public static int Half(int value) => value / 2;

    /// <summary>Пятая часть значения — округление вниз.</summary>
    public static int Fifth(int value) => value / 5;

    /// <summary>
    /// Бросок d100: единицы (1–10, «10» читается как 0 с переносом) и десятки (0–9).
    /// За каждую бонусную/штрафную кость — дополнительная кость десятков; выбирается
    /// лучшая (меньшая) при бонусе и худшая (большая) при штрафе. «00 + 0» = 100.
    /// Одна бонусная кость отменяет одну штрафную и наоборот.
    /// </summary>
    public static PercentileRoll RollPercentile(IRandomSource rng, int bonusDice, int penaltyDice)
    {
        bonusDice = Math.Clamp(bonusDice, 0, 10);
        penaltyDice = Math.Clamp(penaltyDice, 0, 10);

        var net = bonusDice - penaltyDice;
        var extra = Math.Abs(net);
        var tens = new List<int> { rng.Next(0, 9) };
        for (var i = 0; i < extra; i++)
        {
            tens.Add(rng.Next(0, 9));
        }

        var chosen = net > 0 ? tens.Min() : net < 0 ? tens.Max() : tens[0];

        // Единицы: 0 на кости единиц читается как «0» (результат 10 при десятках 1,
        // 100 — только «00» на обеих костях).
        var units = rng.Next(0, 9);
        var value = units == 0 && chosen == 0 ? 100 : chosen * 10 + units;

        return new PercentileRoll(value, units, tens, chosen, net);
    }

    /// <summary>
    /// Уровень успеха: крит 01; чрезвычайный ≤ 1/5; трудный ≤ 1/2; обычный ≤ значение;
    /// крах — 100, а при значении меньше 50 — 96–100 (глава 5 «Крах и критический успех»);
    /// остальное — провал.
    /// </summary>
    public static SuccessLevel ResolveSuccess(int value, int roll)
    {
        value = Math.Clamp(value, 0, 300);
        roll = Math.Clamp(roll, 1, 100);

        if (roll == 1) return SuccessLevel.Critical;
        if (roll == 100 || (value < 50 && roll >= 96)) return SuccessLevel.Fumble;
        if (roll <= Fifth(value)) return SuccessLevel.Extreme;
        if (roll <= Half(value)) return SuccessLevel.Hard;
        if (roll <= value) return SuccessLevel.Regular;
        return SuccessLevel.Failure;
    }

    /// <summary>
    /// Считается ли поставленная задача выполненной: требуется обычный/трудный/
    /// чрезвычайный уровень, а достигнутый должен быть не ниже него
    /// (критический лучше чрезвычайного — глава 5 «Сравнение результатов»).
    /// </summary>
    public static bool IsTaskSuccess(SuccessLevel achieved, Difficulty required) => achieved switch
    {
        SuccessLevel.Critical => true,
        SuccessLevel.Extreme => true,   // чрезвычайный закрывает и обычную, и трудную задачу
        SuccessLevel.Hard => required == Difficulty.Regular || required == Difficulty.Hard,
        SuccessLevel.Regular => required == Difficulty.Regular,
        _ => false
    };

    /// <summary>
    /// Встречная проверка (глава 5): сравнение уровней — критический лучше чрезвычайного,
    /// чрезвычайный лучше трудного, трудный лучше обычного, обычный лучше провала и краха.
    /// При равенстве уровней побеждает большее значение навыка; при равенстве значений — ничья.
    /// </summary>
    public static OpposedOutcome ResolveOpposed(SuccessLevel levelA, int valueA, SuccessLevel levelB, int valueB)
    {
        if (levelA == levelB)
        {
            if (valueA == valueB) return new OpposedOutcome(levelA, levelB, 0, Draw: true);
            return new OpposedOutcome(levelA, levelB, valueA > valueB ? 1 : 2, Draw: false);
        }

        var winner = LevelRank(levelA) > LevelRank(levelB) ? 1 : 2;
        return new OpposedOutcome(levelA, levelB, winner, Draw: false);
    }

    /// <summary>Ранг уровня для сравнения (критический — высший).</summary>
    public static int LevelRank(SuccessLevel level) => level switch
    {
        SuccessLevel.Critical => 6,
        SuccessLevel.Extreme => 5,
        SuccessLevel.Hard => 4,
        SuccessLevel.Regular => 3,
        SuccessLevel.Failure => 2,
        SuccessLevel.Fumble => 1,
        _ => 0
    };

    /// <summary>
    /// Проверка Рассудка (глава 8): d100 ≤ текущего рассудка — успех.
    /// Бонусные и штрафные кости к проверкам Рассудка не применяются.
    /// </summary>
    public static (PercentileRoll Roll, SuccessLevel Level) RollSanity(IRandomSource rng, int currentSan)
    {
        var roll = RollPercentile(rng, 0, 0);
        var level = roll.Value <= Math.Clamp(currentSan, 0, 99) ? SuccessLevel.Regular : SuccessLevel.Failure;
        // Крах в проверке Рассудка: максимум возможной потери (учитывается вызывающим кодом).
        if (roll.Value == 100 || (currentSan < 50 && roll.Value >= 96)) level = SuccessLevel.Fumble;
        return (roll, level);
    }

    /// <summary>
    /// Трата Удачи (глава 5 «Изменение бросков костей за счёт пунктов Удачи»):
    /// разрешена при провале (не крахе) обычной проверки; список стоимостью 1 пункт
    /// за 1 процент; критический успех и крах действуют в любом случае.
    /// Возвращает количество пунктов, переводящее бросок в обычный успех.
    /// null — трата невозможна.
    /// </summary>
    public static int? LuckNeeded(int roll, int value)
    {
        var level = ResolveSuccess(value, roll);
        if (level != SuccessLevel.Failure) return null;
        return roll - value;
    }

    /// <summary>
    /// Серьёзная рана и мгновенная смерть (глава 6 «Раны и лечение»):
    /// меньше половины макс. ПЗ — обычный урон; равен или больше половины — серьёзная рана;
    /// больше макс. ПЗ — мгновенная смерть.
    /// </summary>
    public static (bool MajorWound, bool InstantDeath) ClassifyDamage(int damage, int maxHp)
    {
        if (damage <= 0) return (false, false);
        var major = damage * 2 >= maxHp;
        var instant = damage > maxHp;
        return (major, instant);
    }

    /// <summary>
    /// Порог временного безумия: потеря 5 и более пунктов рассудка по одной причине
    /// требует проверки ИНТ (глава 8 «Временное безумие»).
    /// </summary>
    public const int TemporaryInsanityThreshold = 5;

    /// <summary>Длительность временного безумия: 1d10 часов.</summary>
    public static int TemporaryInsanityHours(IRandomSource rng) => rng.Next(1, 10);

    /// <summary>Проверка ИНТ после тяжёлой потери: успех — безумие, провал — рассудок устоял.</summary>
    public static bool IsTemporaryInsanity(IRandomSource rng, int intelligence, int sanLoss)
    {
        if (sanLoss < TemporaryInsanityThreshold) return false;
        var roll = RollPercentile(rng, 0, 0);
        // При успехе проверки ИНТ сыщик осознаёт весь ужас — безумие вступает в силу.
        return roll.Value <= intelligence;
    }
}
