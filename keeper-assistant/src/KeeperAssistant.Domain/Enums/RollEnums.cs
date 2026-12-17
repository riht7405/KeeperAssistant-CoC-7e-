namespace KeeperAssistant.Domain.Enums;

/// <summary>Вид броска (ТЗ п. 4.5 «Виды бросков», журнал — п. 4.7).</summary>
public enum RollKind
{
    /// <summary>Проверка навыка актора.</summary>
    Skill = 1,

    /// <summary>Проверка характеристики (СИЛ, МОЩ, ИНТ…) или производной (Уклонение).</summary>
    Characteristic = 2,

    /// <summary>Проверка Удачи.</summary>
    Luck = 3,

    /// <summary>Проверка Рассудка с потерей «1/1d6» (глава 8 Книги Хранителя).</summary>
    San = 4,

    /// <summary>Бросок урона (оружие, БкУ, броня).</summary>
    Damage = 5,

    /// <summary>Свободный бросок — произвольная формула.</summary>
    Free = 6,

    /// <summary>Участник встречного броска (победитель определяется по группе OpposedGroupId).</summary>
    Opposed = 7
}

/// <summary>Уровень сложности, требуемый Хранителем (глава 5: обычный / трудный / чрезвычайный).</summary>
public enum Difficulty
{
    Regular = 1,
    Hard = 2,
    Extreme = 3
}

/// <summary>Вид потери рассудка при проверке (глава 8 «Рассудок»).</summary>
public enum SanOutcome
{
    None = 0,
    /// <summary>Провал ИНТ-проверки после потери ≥ 5: рассудок устоял (сыщик рационализировал).</summary>
    Rationalized = 1,
    /// <summary>Успех ИНТ-проверки после потери ≥ 5: временное безумие (1d10 часов).</summary>
    TemporaryInsanity = 2,
    /// <summary>Рассудок упал до 0: неизлечимое безумие (персонаж выходит из-под управления игрока).</summary>
    IncurableInsanity = 3
}
