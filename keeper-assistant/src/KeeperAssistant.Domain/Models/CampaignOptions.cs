namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Гибкие настройки кампании. Сериализуются в JSON-колонку SQLite через EF Core ToJson
/// (архитектурное решение №3 из Architecture Review: расширение полей без миграций схемы —
/// тот же приём позже применит сущность Actor для навыков, инвентаря и состояний).
/// </summary>
public sealed class CampaignOptions
{
    /// <summary>Редакция правил. В MVP всегда «7e».</summary>
    public string Edition { get; set; } = "7e";

    /// <summary>Уровень смертности: standard | lethal | cinematic.</summary>
    public string Mortality { get; set; } = "standard";

    /// <summary>Учёт параметра Удача.</summary>
    public bool LuckEnabled { get; set; } = true;

    /// <summary>Разрешить игрокам самостоятельные броски (ТЗ п. 4.6).</summary>
    public bool AllowPlayerSelfRolls { get; set; } = true;

    /// <summary>Игроки могут дополнять холст заметками, текстами и изображениями
    /// (ТЗ п. 4.3: «добавлять заметки — по настройке»; перемещение токена своего
    /// сыщика разрешено всегда и от этой настройки не зависит).</summary>
    public bool AllowPlayerCanvasEdits { get; set; } = false;

    /// <summary>Видимость листов сыщиков между игроками (ТЗ п. 4.1).</summary>
    public bool ShareSheetsBetweenPlayers { get; set; } = false;

    /// <summary>Режим видимости: private | byLink.</summary>
    public string Visibility { get; set; } = "private";

    /// <summary>Тема оформления: dark | light (п. 8 ТЗ: тёмная по умолчанию).</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>
    /// Проверка значений, пришедших от клиента (редактирование настроек — Фаза 1.2).
    /// null — корректно; иначе машинный код ошибки.
    /// </summary>
    public string? Validate()
    {
        if (!AllowedMortalities.Contains(Mortality)) return "invalid_mortality";
        if (!AllowedVisibility.Contains(Visibility)) return "invalid_visibility";
        if (!AllowedThemes.Contains(Theme)) return "invalid_theme";
        if (string.IsNullOrWhiteSpace(Edition) || Edition.Length > 16) return "invalid_edition";
        return null;
    }

    /// <summary>Нормализация после валидации: тримминг строк.</summary>
    public void Normalize()
    {
        Edition = Edition.Trim();
        Mortality = Mortality.Trim();
        Visibility = Visibility.Trim();
        Theme = Theme.Trim();
    }

    public static readonly string[] AllowedMortalities = ["standard", "lethal", "cinematic"];
    public static readonly string[] AllowedVisibility = ["private", "byLink"];
    public static readonly string[] AllowedThemes = ["dark", "light"];
}
