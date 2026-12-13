namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Пользователь приложения: зарегистрированный аккаунт (email + пароль) или гость,
/// созданный при входе по ссылке-приглашению (простой режим без регистрации, ТЗ п. 0.4).
/// </summary>
public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Нормализованный email; у гостей отсутствует. Уникален среди зарегистрированных.</summary>
    public string? Email { get; set; }

    /// <summary>Хеш пароля в формате PBKDF2 (ASP.NET Core Identity v3). У гостей отсутствует.</summary>
    public string? PasswordHash { get; set; }

    public string DisplayName { get; set; } = "";

    /// <summary>Гостевой аккаунт: без email и пароля, живёт в рамках кампании.</summary>
    public bool IsGuest { get; set; }

    /// <summary>Загрузка аватаров — следующая фаза; путь зарезервирован.</summary>
    public string? AvatarPath { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<CampaignMember> Memberships { get; set; } = [];
}
