using KeeperAssistant.Domain.Dice;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>
/// ТЗ п. 2.1: парсер формул бросков — «2d6+3», «1d10+db», «1d8+1d4», «d100», константы,
/// токен БкУ (в том числе отрицательного «-1» и с юникод-тире «–» из таблицы издания).
/// Детерминированный IRandomSource делает вычисления проверяемыми.
/// </summary>
public class RollFormulaTests
{
    private static DeterministicRandomSource Seq(params int[] values) => new(values);

    [Theory]
    [InlineData("2d6+3")]
    [InlineData("1d10+db")]
    [InlineData("1d8+1d4")]
    [InlineData("d100")]
    [InlineData("3")]
    [InlineData("db")]
    [InlineData("1d3")]
    [InlineData("2d6-1")]
    [InlineData("+1d6")]
    [InlineData("1D10+DB")]        // регистр не важен
    [InlineData("–2")]             // юникод-тире из таблицы БкУ издания
    public void Parse_AcceptsValidExpressions(string expression)
    {
        Assert.NotNull(RollFormula.Parse(expression));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1d")]
    [InlineData("d")]
    [InlineData("2d6+abc")]
    [InlineData("0d6")]
    [InlineData("5d0")]
    [InlineData("1d6*2")]          // умножения не поддерживаем — ошибка, а не молчаливый мусор
    [InlineData("1d6x2")]
    public void Parse_RejectsInvalidExpressions(string expression)
    {
        Assert.Null(RollFormula.Parse(expression));
    }

    [Fact]
    public void Evaluate_SimpleDiceAndConstant()
    {
        // 2d6 + 3: кости дают 4 и 2, константа 3.
        var formula = RollFormula.Parse("2d6+3")!;
        var result = formula.Evaluate(Seq(4, 2));

        Assert.NotNull(result);
        Assert.Equal(9, result!.Total);
        Assert.Equal(2, result.Terms.Count);
        Assert.False(result.Terms[0].IsDamageBonus);
        Assert.Equal(3, result.Terms[1].Subtotal);
    }

    [Fact]
    public void Evaluate_DamageBonusToken_ExpandsConstantDb()
    {
        // 1d10+db при БкУ «+2»: кость 7 + БкУ 2.
        var formula = RollFormula.Parse("1d10+db")!;
        var result = formula.Evaluate(Seq(7), "+2");

        Assert.NotNull(result);
        Assert.Equal(9, result!.Total);
        Assert.Contains(result.Terms, t => t.IsDamageBonus && t.Subtotal == 2);
    }

    [Fact]
    public void Evaluate_DamageBonusToken_ExpandsDiceDb()
    {
        // 1d6+db при БкУ «+1D6»: кость оружия 3, кость БкУ 5 → 8.
        var formula = RollFormula.Parse("1d6+db")!;
        var result = formula.Evaluate(Seq(3, 5), "+1D6");

        Assert.NotNull(result);
        Assert.Equal(8, result!.Total);
    }

    [Fact]
    public void Evaluate_NegativeDamageBonus_WithUnicodeDash()
    {
        // 1d6+db при БкУ «–1»: 4 − 1 = 3 (сумма может уйти ниже — урон клампует вызывающий код).
        var formula = RollFormula.Parse("1d6+db")!;
        var result = formula.Evaluate(Seq(4), "–1");

        Assert.NotNull(result);
        Assert.Equal(3, result!.Total);
    }

    [Fact]
    public void Evaluate_WithoutDbToken_WhenFormulaNeedsIt_ReturnsNull()
    {
        var formula = RollFormula.Parse("1d10+db")!;
        Assert.Null(formula.Evaluate(Seq(7), null));
    }

    [Fact]
    public void Evaluate_MultipleDiceTerms_KeepsBreakdown()
    {
        var formula = RollFormula.Parse("1d8+1d4")!;
        var result = formula.Evaluate(Seq(6, 2));

        Assert.NotNull(result);
        Assert.Equal(8, result!.Total);
        Assert.Equal([6], result.Terms[0].Rolls);
        Assert.Equal([2], result.Terms[1].Rolls);
        Assert.Contains("1d8", result.Breakdown);
    }

    [Fact]
    public void MaxValue_ComputesStaticMaximum_IncludingDb()
    {
        Assert.Equal(15, RollFormula.Parse("2d6+3")!.MaxValue());
        Assert.Equal(16, RollFormula.Parse("1d10+db")!.MaxValue("+1D6"));
        Assert.Equal(4, RollFormula.Parse("1d4")!.MaxValue());
    }

    [Fact]
    public void Parse_EnforcesLengthLimit()
    {
        Assert.Null(RollFormula.Parse(new string('1', 65)));   // длиннее лимита
        Assert.Null(RollFormula.Parse(new string('1', 40)));   // переполнение числового литерала
        Assert.NotNull(RollFormula.Parse("2d6+3"));            // обычная формула короче лимита
    }

    [Fact]
    public void ParseDamageBonus_Zero_AndPlusForms()
    {
        Assert.NotNull(RollFormula.ParseDamageBonus("0"));
        Assert.NotNull(RollFormula.ParseDamageBonus("+1D4"));
        Assert.NotNull(RollFormula.ParseDamageBonus("-1"));
        Assert.NotNull(RollFormula.ParseDamageBonus("–1"));
        Assert.Null(RollFormula.ParseDamageBonus(null));
        Assert.Null(RollFormula.ParseDamageBonus(""));
    }

    [Fact]
    public void DeterministicSource_ReplaysSequence()
    {
        var rng = Seq(1, 3, 5);
        Assert.Equal(1, rng.Next(1, 6));
        Assert.Equal(3, rng.Next(1, 6));
        Assert.Equal(5, rng.Next(1, 6));
        Assert.Equal(1, rng.Next(1, 6)); // по исчерпании — заново
    }
}
