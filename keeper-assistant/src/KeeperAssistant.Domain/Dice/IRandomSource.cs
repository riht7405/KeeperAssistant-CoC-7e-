namespace KeeperAssistant.Domain.Dice;

/// <summary>
/// Источник случайности для бросков (ТЗ п. 2.1–2.5). Абстракция нужна, чтобы
/// движок правил был детерминируем в юнит-тестах: тесты подставляют
/// фиксированную последовательность вместо Random.Shared.
/// NextInt(0, 9) возвращает 0..9 включительно (кости d10: «0» на десятках —
/// «00», на единицах — десятки результата).
/// </summary>
public interface IRandomSource
{
    /// <summary>Целое в диапазоне [minInclusive, maxInclusive].</summary>
    int Next(int minInclusive, int maxInclusive);
}

/// <summary>Продакшн-источник случайности.</summary>
public sealed class SystemRandomSource : IRandomSource
{
    public static readonly SystemRandomSource Shared = new();

    public int Next(int minInclusive, int maxInclusive) => Random.Shared.Next(minInclusive, maxInclusive + 1);
}

/// <summary>
/// Детерминированный источник для тестов и проверяемых сценариев:
/// выдаёт числа из очереди по порядку, по исчерпании — начинает заново.
/// </summary>
public sealed class DeterministicRandomSource(params int[] sequence) : IRandomSource
{
    private int _position;

    public int Next(int minInclusive, int maxInclusive)
    {
        if (sequence.Length == 0) throw new InvalidOperationException("DeterministicRandomSource: пустая последовательность.");
        var value = sequence[_position % sequence.Length];
        _position++;
        if (value < minInclusive || value > maxInclusive)
        {
            throw new InvalidOperationException(
                $"DeterministicRandomSource: значение {value} вне диапазона [{minInclusive}, {maxInclusive}].");
        }

        return value;
    }
}
