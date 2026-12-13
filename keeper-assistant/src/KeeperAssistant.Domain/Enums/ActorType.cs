namespace KeeperAssistant.Domain.Enums;

/// <summary>Тип актора (ТЗ п. 4.4): единая структура данных, разный тип.</summary>
public enum ActorType
{
    /// <summary>Персонаж игрока — сыщик, привязан к участнику кампании.</summary>
    Pc = 1,

    /// <summary>Неигровой персонаж.</summary>
    Npc = 2,

    /// <summary>Монстр.</summary>
    Monster = 3
}
