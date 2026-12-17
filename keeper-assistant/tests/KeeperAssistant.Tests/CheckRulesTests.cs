using KeeperAssistant.Domain.Dice;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Rules;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Математика проверок 7-й редакции по Книге Хранителя (глава 5 «Игровая система»,
/// глава 8 «Рассудок», глава 6 «Раны и лечение»): d100 из десятков и единиц,
/// бонусные/штрафные кости, шесть уровней результата, крах 96–100/100, встречные
/// проверки, трата Удачи, пороги серьёзной раны и временного безумия.
/// </summary>
public class CheckRulesTests
{
    private static DeterministicRandomSource Seq(params int[] values) => new(values);

    // ── Бросок d100 и бонусные/штрафные кости ──

    [Fact]
    public void RollPercentile_WithoutDice_UsesSingleTens()
    {
        // Десятки 4, единицы 7 → 47.
        var roll = CheckRules.RollPercentile(Seq(4, 7), 0, 0);
        Assert.Equal(47, roll.Value);
        Assert.Equal(7, roll.UnitsDie);
        Assert.Equal(4, roll.ChosenTens);
        Assert.False(roll.IsBonus);
        Assert.False(roll.IsPenalty);
    }

    [Fact]
    public void RollPercentile_BothZero_IsHundred()
    {
        var roll = CheckRules.RollPercentile(Seq(0, 0), 0, 0);
        Assert.Equal(100, roll.Value);
    }

    [Fact]
    public void RollPercentile_UnitsZero_TensNine_IsNinety()
    {
        // «0» на единицах — нулевые единицы: 9×10 + 0 = 90.
        var roll = CheckRules.RollPercentile(Seq(9, 0), 0, 0);
        Assert.Equal(90, roll.Value);
    }

    [Fact]
    public void BonusDice_TakesLowestTens()
    {
        // Книга Хранителя: «выберите ту кость с десятками, на которой выпал лучший
        // (то есть более низкий) результат». Пример из главы: десятки {4, 2}, единицы 4 → 24.
        var roll = CheckRules.RollPercentile(Seq(4, 2, 4), 1, 0);
        Assert.Equal(24, roll.Value);
        Assert.True(roll.IsBonus);
        Assert.Equal(2, roll.ChosenTens);
        Assert.Equal(2, roll.TensCandidates.Count);
    }

    [Fact]
    public void PenaltyDice_TakesHighestTens()
    {
        // Пример Харрисона: десятки {2, 4}, единицы 1, штрафная кость → 41.
        var roll = CheckRules.RollPercentile(Seq(2, 4, 1), 0, 1);
        Assert.Equal(41, roll.Value);
        Assert.True(roll.IsPenalty);
    }

    [Fact]
    public void BonusAndPenaltyDice_CancelOut()
    {
        // Одна бонусная отменяет одну штрафную: остаётся одна десятка {4}.
        var roll = CheckRules.RollPercentile(Seq(4, 2, 9), 1, 1);
        Assert.Equal(4, roll.TensCandidates.Count == 1 ? roll.ChosenTens : -1);
        Assert.False(roll.IsBonus);
        Assert.False(roll.IsPenalty);
        Assert.Equal(0, roll.NetBonusDice);
    }

    [Fact]
    public void BonusDice_WithZeroUnits_AndChosenZeroTens_IsHundred()
    {
        // Бонусная кость выбрала «00», единицы «0» → 100 (единственный путь к сотне с бонусом).
        var roll = CheckRules.RollPercentile(Seq(0, 7, 0), 1, 0);
        Assert.Equal(100, roll.Value);
    }

    [Fact]
    public void RollPercentile_ClampsDiceCounts()
    {
        // Защита от мусора: больше 10 кубов любого вида быть не может.
        var roll = CheckRules.RollPercentile(Seq(0), 99, 99);
        Assert.Equal(0, roll.NetBonusDice);
    }

    // ── Шесть результатов проверки (глава 5) ──

    [Theory]
    [InlineData(50, 1, SuccessLevel.Critical)]     // крит — всегда 01
    [InlineData(0, 1, SuccessLevel.Critical)]      // даже при навыке 0
    [InlineData(50, 10, SuccessLevel.Extreme)]     // 1/5 от 50
    [InlineData(50, 25, SuccessLevel.Hard)]        // 1/2 от 50
    [InlineData(50, 50, SuccessLevel.Regular)]
    [InlineData(50, 51, SuccessLevel.Failure)]
    [InlineData(50, 100, SuccessLevel.Fumble)]     // значение ≥ 50: крах только на 100
    [InlineData(55, 99, SuccessLevel.Failure)]     // 96–99 при значении ≥ 50 — не крах
    [InlineData(45, 96, SuccessLevel.Fumble)]      // значение < 50: 96–100 — крах
    [InlineData(45, 100, SuccessLevel.Fumble)]
    [InlineData(49, 96, SuccessLevel.Fumble)]      // граница: 49 < 50
    [InlineData(50, 96, SuccessLevel.Failure)]     // граница: 50 ≥ 50
    [InlineData(65, 13, SuccessLevel.Extreme)]     // 65/5 = 13
    [InlineData(65, 32, SuccessLevel.Hard)]        // floor(65/2) = 32
    [InlineData(65, 33, SuccessLevel.Regular)]
    [InlineData(65, 65, SuccessLevel.Regular)]
    public void ResolveSuccess_FollowsSevenEditionTable(int value, int roll, SuccessLevel expected)
    {
        Assert.Equal(expected, CheckRules.ResolveSuccess(value, roll));
    }

    [Theory]
    [InlineData(45, 9)]     // floor(45/5) = 9
    [InlineData(44, 8)]     // floor(44/5) = 8 — округление вниз
    [InlineData(70, 14)]
    [InlineData(69, 13)]
    public void Half_And_Fifth_RoundDown(int value, int fifth)
    {
        Assert.Equal(fifth, CheckRules.Fifth(value));
        Assert.Equal(value / 2, CheckRules.Half(value));
    }

    // ── Поставленная задача: требуемая сложность против достигнутого уровня ──

    [Theory]
    [InlineData(SuccessLevel.Regular, Difficulty.Regular, true)]
    [InlineData(SuccessLevel.Hard, Difficulty.Regular, true)]
    [InlineData(SuccessLevel.Extreme, Difficulty.Regular, true)]
    [InlineData(SuccessLevel.Critical, Difficulty.Extreme, true)]
    [InlineData(SuccessLevel.Regular, Difficulty.Hard, false)]
    [InlineData(SuccessLevel.Hard, Difficulty.Extreme, false)]
    [InlineData(SuccessLevel.Failure, Difficulty.Regular, false)]
    public void IsTaskSuccess_ComparesAchievedWithRequired(SuccessLevel achieved, Difficulty required, bool expected)
    {
        Assert.Equal(expected, CheckRules.IsTaskSuccess(achieved, required));
    }

    // ── Встречные проверки ──

    [Fact]
    public void Opposed_HigherLevelWins()
    {
        var outcome = CheckRules.ResolveOpposed(SuccessLevel.Hard, 60, SuccessLevel.Regular, 80);
        Assert.Equal(1, outcome.WinnerSide);
        Assert.False(outcome.Draw);
    }

    [Fact]
    public void Opposed_SameLevel_HigherValueWins()
    {
        var outcome = CheckRules.ResolveOpposed(SuccessLevel.Regular, 65, SuccessLevel.Regular, 55);
        Assert.Equal(1, outcome.WinnerSide);
    }

    [Fact]
    public void Opposed_SameLevelAndValue_IsDraw()
    {
        var outcome = CheckRules.ResolveOpposed(SuccessLevel.Regular, 60, SuccessLevel.Regular, 60);
        Assert.True(outcome.Draw);
        Assert.Equal(0, outcome.WinnerSide);
    }

    [Fact]
    public void Opposed_BeatsFailure_AndFailureBeatsFumble()
    {
        Assert.Equal(1, CheckRules.ResolveOpposed(SuccessLevel.Regular, 40, SuccessLevel.Failure, 90).WinnerSide);
        Assert.Equal(1, CheckRules.ResolveOpposed(SuccessLevel.Failure, 40, SuccessLevel.Fumble, 90).WinnerSide);
    }

    [Fact]
    public void LevelRank_FollowsBookOrdering()
    {
        Assert.True(CheckRules.LevelRank(SuccessLevel.Critical) > CheckRules.LevelRank(SuccessLevel.Extreme));
        Assert.True(CheckRules.LevelRank(SuccessLevel.Extreme) > CheckRules.LevelRank(SuccessLevel.Hard));
        Assert.True(CheckRules.LevelRank(SuccessLevel.Hard) > CheckRules.LevelRank(SuccessLevel.Regular));
        Assert.True(CheckRules.LevelRank(SuccessLevel.Regular) > CheckRules.LevelRank(SuccessLevel.Failure));
        Assert.True(CheckRules.LevelRank(SuccessLevel.Failure) > CheckRules.LevelRank(SuccessLevel.Fumble));
    }

    // ── Проверка Рассудка (глава 8) ──

    [Fact]
    public void RollSanity_Success_WhenRollNotAboveCurrentSan()
    {
        var (roll, level) = CheckRules.RollSanity(Seq(3, 4), 45); // 34 ≤ 45
        Assert.Equal(SuccessLevel.Regular, level);
        Assert.Equal(34, roll.Value);
    }

    [Fact]
    public void RollSanity_Failure_WhenRollAboveCurrentSan()
    {
        var (_, level) = CheckRules.RollSanity(Seq(8, 5), 45); // 85 > 45
        Assert.Equal(SuccessLevel.Failure, level);
    }

    [Fact]
    public void RollSanity_Fumble_AtHundred()
    {
        var (_, level) = CheckRules.RollSanity(Seq(0, 0), 45);
        Assert.Equal(SuccessLevel.Fumble, level);
    }

    [Fact]
    public void RollSanity_NoBonusDice_ByRule()
    {
        // Бонусные кости передаются 0/0 — правило главы 8 «бонусные и штрафные кости
        // к проверкам Рассудка не применяются»; метод вообще их не принимает.
        var (roll, _) = CheckRules.RollSanity(Seq(2, 9), 99);
        Assert.Single(roll.TensCandidates);
    }

    [Fact]
    public void TemporaryInsanity_RequiresLossOfFiveOrMore_AndSuccessOnInt()
    {
        const int threshold = CheckRules.TemporaryInsanityThreshold;
        Assert.Equal(5, threshold);

        // ИНТ 60, бросок 40 ≤ 60 — сыщик осознаёт ужас: безумие.
        Assert.True(CheckRules.IsTemporaryInsanity(Seq(4, 0), 60, 5));
        // Провал ИНТ: рассудок устоял.
        Assert.False(CheckRules.IsTemporaryInsanity(Seq(8, 0), 60, 5));
        // Потеря меньше пяти: проверка не назначается вовсе.
        Assert.False(CheckRules.IsTemporaryInsanity(Seq(1, 0), 60, 4));
    }

    [Fact]
    public void TemporaryInsanityHours_IsOneD10()
    {
        Assert.Equal(7, CheckRules.TemporaryInsanityHours(Seq(7)));
    }

    // ── Трата Удачи ──

    [Fact]
    public void LuckNeeded_OnPlainFailure_EqualsDifference()
    {
        Assert.Equal(8, CheckRules.LuckNeeded(58, 50));
    }

    [Fact]
    public void LuckNeeded_NotAllowedOnSuccessCriticalOrFumble()
    {
        Assert.Null(CheckRules.LuckNeeded(25, 50));  // успех — удача не нужна
        Assert.Null(CheckRules.LuckNeeded(1, 50));   // критический успех
        Assert.Null(CheckRules.LuckNeeded(100, 50)); // крах
        Assert.Null(CheckRules.LuckNeeded(96, 45));  // крах при значении < 50
    }

    // ── Раны (глава 6 «Раны и лечение») ──

    [Theory]
    [InlineData(4, 10, false, false)]   // меньше половины — обычный урон
    [InlineData(5, 10, true, false)]    // ровно половина — серьёзная рана
    [InlineData(10, 10, true, false)]   // равен максимуму — серьёзная рана («при смерти»)
    [InlineData(11, 10, true, true)]    // больше максимума — мгновенная смерть
    [InlineData(0, 10, false, false)]
    public void ClassifyDamage_FollowsWoundThresholds(int damage, int maxHp, bool major, bool instant)
    {
        var (majorWound, instantDeath) = CheckRules.ClassifyDamage(damage, maxHp);
        Assert.Equal(major, majorWound);
        Assert.Equal(instant, instantDeath);
    }
}
