namespace KeeperAssistant.Web.Client.Services;

/// <summary>Человекочитаемые имена ролей, статусов и ошибок (русский интерфейс, ТЗ п. 7).</summary>
public static class Display
{
    public static string Role(string role) => role switch
    {
        "Keeper" => "Хранитель",
        "Player" => "Игрок",
        "Observer" => "Наблюдатель",
        _ => role
    };

    public static string Status(string status) => status switch
    {
        "Active" => "Активна",
        "Archived" => "В архиве",
        _ => status
    };

    public static string ActorType(string type) => type switch
    {
        "Pc" => "Сыщик",
        "Npc" => "NPC",
        "Monster" => "Монстр",
        _ => type
    };

    public static string Error(string code) => code switch
    {
        "unauthorized" => "Нужно войти в аккаунт.",
        "forbidden" => "Недостаточно прав: действие доступно Хранителю.",
        "not_found" => "Кампания не найдена или у вас нет доступа.",
        "invalid_xsrf" => "Проверка безопасности не пройдена. Обновите страницу.",
        "invalid_name" => "Название кампании — обязательное поле (до 128 символов).",
        "invalid_description" => "Описание слишком длинное (до 2048 символов).",
        "invalid_setting" => "Сеттинг — до 64 символов.",
        "invalid_role" => "Некорректная роль приглашения.",
        "invite_not_found" => "Приглашение не найдено.",
        "invite_revoked" => "Ссылка отозвана Хранителем.",
        "invite_expired" => "Срок действия ссылки истёк.",
        "campaign_inactive" => "Кампания заархивирована.",
        "bad_password" => "Неверный пароль доступа.",
        "invalid_password" => "Пароль доступа слишком длинный (до 128 символов).",
        "email_taken" => "Пользователь с таким email уже зарегистрирован.",
        "bad_credentials" => "Неверный email или пароль.",
        "invalid_type" => "Выберите корректный тип актора.",
        "invalid_player" => "Привязать можно только участника кампании — и только сыщика.",
        "field_not_allowed" => "Это поле правит только Хранитель.",
        "actor_locked" => "Хранитель закрыл лист от правок игрока.",
        "invalid_notes" => "Заметка слишком длинная (до 8192 символов).",
        "invalid_mortality" => "Некорректный уровень смертности.",
        "invalid_visibility" => "Некорректный режим видимости.",
        "invalid_theme" => "Некорректная тема оформления.",
        "invalid_edition" => "Некорректная редакция правил.",
        "file_too_large" => "Портрет слишком большой (максимум 2 МБ).",
        "invalid_file" => "Файл не подходит: нужен PNG, JPG, WebP или GIF до 2 МБ.",
        _ => "Произошла ошибка. Попробуйте ещё раз."
    };
}
