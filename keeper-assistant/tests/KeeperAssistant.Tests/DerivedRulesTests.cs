using KeeperAssistant.Domain.Rules;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// Автопересчёт производных по правилам «Зов Ктулху. Книга Хранителя» (7-я ред.): ПЗ, ПМ, РАС, Уклонение, БкУ/Компл, СКО.
/// </summary>
public class DerivedRulesTests
{
    [Theory]
    [InlineData(50, 55, 10)]   // (50+55)/10 = 10
    [InlineData(70, 70, 14)]
    [InlineData(1, 1, 0)]      // вырожденный случай
    [InlineData(65, 64, 12)]
    public void MaxHp_IsFloorOfConPlusSizOverTen(int con, int siz, int expected) =>
        Assert.Equal(expected, DerivedRules.MaxHp(con, siz));

    [Theory]
    [InlineData(50, 10)]
    [InlineData(55, 11)]
    [InlineData(49, 9)]        // округление вниз
    [InlineData(0, 0)]
    public void MaxMp_IsFloorOfPowOverFive(int pow, int expected) =>
        Assert.Equal(expected, DerivedRules.MaxMp(pow));

    [Theory]
    [InlineData(15, 15)]   // РАС = МОЩ (Книга Хранителя)
    [InlineData(50, 50)]
    [InlineData(90, 90)]
    [InlineData(0, 0)]
    public void StartingSan_EqualsPow(int pow, int expected) =>
        Assert.Equal(expected, DerivedRules.StartingSan(pow));

    [Fact]
    public void StartingSan_IsCappedAt99() =>
        Assert.Equal(99, DerivedRules.StartingSan(120)); // потолок без знаний Мифов Ктулху

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 25)]
    [InlineData(60, 30)]
    [InlineData(61, 30)]   // 1/2 ЛВК — округление вниз
    public void Dodge_IsHalfOfDex(int dex, int expected) =>
        Assert.Equal(expected, DerivedRules.Dodge(dex));

    // ── Таблица БкУ/Компл (сумма СИЛ+ТЕЛ) ──

    [Theory]
    [InlineData(30, 30, "–2", -2)]    // 60
    [InlineData(40, 25, "–1", -1)]    // 65
    [InlineData(45, 40, "0", 0)]      // 85
    [InlineData(70, 65, "+1D4", 1)]   // 135
    [InlineData(80, 100, "+1D6", 2)]  // 180
    [InlineData(90, 150, "+2D6", 3)]  // 240
    [InlineData(150, 150, "+3D6", 4)] // 300
    [InlineData(200, 200, "+4D6", 5)] // 400
    [InlineData(250, 200, "+5D6", 6)] // 450
    [InlineData(300, 300, "+6D6", 7)] // 600
    public void DamageBonusAndBuild_FollowsSevenEditionTable(int str, int siz, string db, int build)
    {
        var (actualDb, actualBuild) = DerivedRules.DamageBonusAndBuild(str, siz);
        Assert.Equal(db, actualDb);
        Assert.Equal(build, actualBuild);
    }

    [Theory]
    [InlineData(40, 24, "–2", -2)]    // 64 — верхняя граница «–2»
    [InlineData(40, 25, "–1", -1)]    // 65 — нижняя граница «–1»
    [InlineData(60, 64, "0", 0)]      // 124 — верхняя граница «0»
    [InlineData(65, 60, "+1D4", 1)]   // 125 — нижняя граница «+1D4»
    public void DamageBonus_Boundaries(int str, int siz, string db, int build)
    {
        var (actualDb, actualBuild) = DerivedRules.DamageBonusAndBuild(str, siz);
        Assert.Equal(db, actualDb);
        Assert.Equal(build, actualBuild);
    }

    // ── Move: сравнение СИЛ/ТЕЛ/ЛВК ──

    [Theory]
    [InlineData(50, 60, 40, 7)]   // обе ниже ТЕЛ
    [InlineData(70, 60, 40, 8)]   // СИЛ выше ТЕЛ
    [InlineData(50, 60, 70, 8)]   // ЛВК выше ТЕЛ
    [InlineData(70, 60, 70, 9)]   // обе выше ТЕЛ
    [InlineData(60, 60, 60, 7)]   // равенства не считаются «выше»
    public void MoveRate_ComparesStrAndDexWithSiz(int str, int siz, int dex, int expected) =>
        Assert.Equal(expected, DerivedRules.MoveRate(str, siz, dex));

    // ── Зажим текущих значений при изменении характеристик ──

    [Fact]
    public void RecalculateVitals_ClampsCurrentToNewMax()
    {
        var stats = new KeeperAssistant.Domain.Models.ActorStats
        {
            Con = 50, Siz = 50, Pow = 50,
            Hp = 10, Mp = 10   // при новых максимумах 10/10
        };

        // Характеристики уменьшились: максимум HP теперь (30+30)/10 = 6, MP = 40/5 = 8.
        stats.Con = 30;
        stats.Siz = 30;
        stats.Pow = 40;
        DerivedRules.RecalculateVitals(stats);

        Assert.Equal(6, stats.Hp);
        Assert.Equal(8, stats.Mp);
    }

    [Fact]
    public void RecalculateVitals_DoesNotLowerCurrentWhenMaxGrew()
    {
        var stats = new KeeperAssistant.Domain.Models.ActorStats
        {
            Con = 50, Siz = 50, Pow = 50, Hp = 4, Mp = 2
        };

        stats.Con = 80;
        stats.Siz = 80;
        DerivedRules.RecalculateVitals(stats);

        Assert.Equal(4, stats.Hp);   // 4 <= 16 — остаётся
        Assert.Equal(2, stats.Mp);
    }
}
