namespace KeeperAssistant.Domain.Dice;

/// <summary>Один элемент раскладки броска: кости или константа (для интерфейса).</summary>
public sealed record FormulaTerm(string Description, IReadOnlyList<int> Rolls, int Subtotal, bool IsDamageBonus);

/// <summary>Результат вычисления формулы: сумма и раскладка по костям.</summary>
public sealed record FormulaRollResult(int Total, IReadOnlyList<FormulaTerm> Terms)
{
    /// <summary>Человекочитаемая раскладка: «1d10 [7] + 1d4 [3] + БкУ 1d6 [2] = 12».</summary>
    public string Breakdown => string.Join(" + ",
        Terms.Select(t => $"{t.Description} [{(t.Rolls.Count > 0 ? string.Join(", ", t.Rolls) : t.Subtotal)}] = {t.Subtotal}")) + $" → {Total}";
}

/// <summary>
/// Разобранная формула броска (ТЗ п. 2.1): <c>2d6+3</c>, <c>1d10+db</c>, <c>1d8+1d4</c>,
/// <c>1d3</c>, <c>d100</c>, <c>db</c>. Токен <c>db</c> разворачивается в бонус к урону
/// актора (строка вида «+1D4», «-1», «+2D6» — DerivedRules.DamageBonusAndBuild).
/// Грамматика: выражение = слагаемое (+|- слагаемое)*; слагаемое = NdS | число | db.
/// Ограничения защищают от мусора из клиента: ≤ 64 символа, ≤ 10 слагаемых,
/// ≤ 20 костей в слагаемом, 1 ≤ S ≤ 1000.
/// </summary>
public sealed class RollFormula
{
    public const int MaxLength = 64;
    public const int MaxTerms = 10;
    public const int MaxDice = 20;
    public const int MaxSides = 1000;

    private RollFormula(IReadOnlyList<Term> terms, string source)
    {
        Terms = terms;
        Source = source;
    }

    public string Source { get; }

    private IReadOnlyList<Term> Terms { get; }

    private sealed record Term(int Sign, int DiceCount, int Sides)
    {
        /// <summary>Sides == 0 — константа; Sides == -1 — токен БкУ.</summary>
        public const int Constant = 0;
        public const int DamageBonus = -1;
    }

    /// <summary>Разобрать формулу; null — синтаксическая ошибка или нарушение лимитов.</summary>
    public static RollFormula? Parse(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;

        // Нормализация: юникодные минусы («–» из таблицы БкУ, «−» математический),
        // латинская «d»/«D», «х»/«X» игнорируются как мусор.
        var normalized = expression.Trim()
            .ToLowerInvariant()
            .Replace("–", "-")
            .Replace("−", "-")
            .Replace('д', 'd');

        if (normalized.Length is 0 or > MaxLength) return null;

        var terms = new List<Term>();
        var sign = 1;
        var position = 0;

        while (position < normalized.Length)
        {
            // Знак перед слагаемым.
            if (normalized[position] == '+')
            {
                if (terms.Count == 0 && position == 0)
                {
                    // «+1d6» — допустимая форма с ведущим плюсом.
                }
                else
                {
                    sign = 1;
                }

                position++;
            }
            else if (normalized[position] == '-')
            {
                sign = -1;
                position++;
            }

            if (position >= normalized.Length) return null;

            if (MatchKeyword(normalized, ref position, "db"))
            {
                terms.Add(new Term(sign, 1, Term.DamageBonus));
            }
            else if (char.IsDigit(normalized[position]) || normalized[position] == 'd')
            {
                int first;
                if (normalized[position] == 'd')
                {
                    // «d100» — количество костей опущено: одна кость.
                    first = 1;
                }
                else
                {
                    var start = position;
                    while (position < normalized.Length && char.IsDigit(normalized[position])) position++;
                    if (position - start > 4) return null; // защита от переполнения int
                    first = int.Parse(normalized[start..position]);
                }

                // NdS или чистая константа.
                if (position < normalized.Length && normalized[position] == 'd')
                {
                    position++;
                    if (position >= normalized.Length || !char.IsDigit(normalized[position])) return null;

                    var sidesStart = position;
                    while (position < normalized.Length && char.IsDigit(normalized[position])) position++;
                    if (position - sidesStart > 4) return null; // защита от переполнения int
                    var sides = int.Parse(normalized[sidesStart..position]);

                    // «1d6» = одно слагаемое с 1d6; «2d6» — две кости в одном слагаемом;
                    // «2d6x5»-умножения не поддерживаем (мусор после числа — ошибка).
                    if (sides is < 1 or > MaxSides || first is < 1 or > MaxDice) return null;
                    if (position < normalized.Length && normalized[position] != '+' && normalized[position] != '-')
                    {
                        return null;
                    }

                    terms.Add(new Term(sign, first, sides));
                }
                else
                {
                    if (position < normalized.Length && normalized[position] != '+' && normalized[position] != '-')
                    {
                        return null;
                    }

                    // Константа: значение (со знаком) хранится в поле множителя.
                    terms.Add(new Term(sign * first, 1, Term.Constant));
                }
            }
            else
            {
                return null;
            }

            if (terms.Count > MaxTerms) return null;
        }

        if (terms.Count == 0) return null;

        return new RollFormula(terms, normalized);
    }

    /// <summary>Разобрать строку бонуса к урону («+1D4», «-1», «+2D6», «0») в подформулу.</summary>
    public static RollFormula? ParseDamageBonus(string? damageBonus)
    {
        if (string.IsNullOrWhiteSpace(damageBonus)) return null;
        var trimmed = damageBonus.Trim();
        if (trimmed == "0") return Parse("0");
        return Parse(trimmed.StartsWith('+') ? trimmed[1..] : trimmed);
    }

    private static bool MatchKeyword(string text, ref int position, string keyword)
    {
        if (position + keyword.Length > text.Length) return false;
        if (string.Compare(text, position, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        position += keyword.Length;
        return true;
    }

    /// <summary>
    /// Вычислить сумму. <paramref name="damageBonus"/> — строка БкУ актора
    /// («+1D4»/«-1»); нужна, только если формула содержит токен db.
    /// </summary>
    public FormulaRollResult? Evaluate(IRandomSource rng, string? damageBonus = null)
    {
        var resultTerms = new List<FormulaTerm>();
        var total = 0;

        foreach (var term in Terms)
        {
            if (term.Sides == Term.DamageBonus)
            {
                var dbFormula = ParseDamageBonus(damageBonus);
                if (dbFormula is null) return null; // токен db без известного БкУ

                var dbResult = dbFormula.Evaluate(rng);
                if (dbResult is null) return null;

                // БкУ вкладывается одной строкой раскладки.
                var dbSubtotal = dbResult.Total * term.Sign;
                resultTerms.Add(new FormulaTerm(
                    "БкУ", dbResult.Terms.SelectMany(t => t.Rolls).ToList(), dbSubtotal, IsDamageBonus: true));
                total += dbSubtotal;
            }
            else if (term.Sides == Term.Constant)
            {
                resultTerms.Add(new FormulaTerm(term.Sign.ToString("+0;-0"), [], term.Sign, IsDamageBonus: false));
                total += term.Sign;
            }
            else
            {
                var rolls = new List<int>(term.DiceCount);
                for (var i = 0; i < term.DiceCount; i++)
                {
                    rolls.Add(rng.Next(1, term.Sides));
                }

                var subtotal = rolls.Sum() * term.Sign;
                resultTerms.Add(new FormulaTerm($"{term.DiceCount}d{term.Sides}", rolls, subtotal, IsDamageBonus: false));
                total += subtotal;
            }
        }

        return new FormulaRollResult(total, resultTerms);
    }

    /// <summary>Статический максимум формулы (для краха в проверке Рассудка: теряется максимум).</summary>
    public int? MaxValue(string? damageBonus = null)
    {
        var total = 0;
        foreach (var term in Terms)
        {
            if (term.Sides == Term.DamageBonus)
            {
                var dbFormula = ParseDamageBonus(damageBonus);
                if (dbFormula is null) return null;
                total += dbFormula.MaxValue()!.Value * term.Sign;
            }
            else if (term.Sides == Term.Constant)
            {
                total += term.Sign;
            }
            else
            {
                total += term.DiceCount * term.Sides * term.Sign;
            }
        }

        return total;
    }
}
