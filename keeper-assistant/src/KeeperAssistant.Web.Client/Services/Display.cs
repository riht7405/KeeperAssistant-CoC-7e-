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
        // ── Фаза 2: броски ──
        "invalid_target" => "Цель проверки не найдена у этого актора (навык или характеристика).",
        "invalid_difficulty" => "Некорректный уровень сложности.",
        "invalid_dice" => "Бонусных и штрафных кубов — не более 10 каждого вида.",
        "invalid_expression" => "Формула не распознана. Примеры: 2d6+3, 1d10+db, 1d8+1d4.",
        "self_rolls_disabled" => "Хранитель запретил самостоятельные броски игроков.",
        "luck_disabled" => "В этой кампании Удача не используется.",
        "not_enough_luck" => "Удачи не хватает: нужно потратить больше, чем есть у актора.",
        "cannot_spend_luck" => "Удачу нельзя тратить на этот бросок (крит/крах, повторные, урон, РАС, встречные).",
        "cannot_push" => "Этот бросок нельзя повторить с риском: push допускается один раз и только после провала.",
        "suggestion_not_active" => "Предложение уже исполнено или отменено.",
        "suggestion_expired" => "Срок предложения истёк.",
        "already_executed" => "Предложение уже исполнено.",
        "san_not_tracked" => "У этого актора рассудок не отслеживается («РАС –»).",
        "cannot_undo" => "Откат недоступен: не Хранитель, старше суток или уже отменено.",
        _ => "Произошла ошибка. Попробуйте ещё раз."
    };

    // ── Фаза 2: человекочитаемые подписи правил 7e ──

    public static string SuccessLevel(string? level) => level switch
    {
        "Critical" => "критический успех",
        "Extreme" => "чрезвычайный",
        "Hard" => "трудный",
        "Regular" => "обычный",
        "Failure" => "провал",
        "Fumble" => "крах",
        _ => "скрытый бросок"
    };

    public static string Difficulty(string difficulty) => difficulty switch
    {
        "Hard" => "трудная",
        "Extreme" => "чрезвычайная",
        _ => "обычная"
    };

    public static string RollKind(string kind) => kind switch
    {
        "Skill" => "навык",
        "Characteristic" => "характеристика",
        "Luck" => "удача",
        "San" => "рассудок",
        "Damage" => "урон",
        "Opposed" => "встречный",
        "Free" => "свободный",
        _ => "бросок"
    };

    public static string SanOutcome(string? outcome) => outcome switch
    {
        "TemporaryInsanity" => "временное безумие",
        "IncurableInsanity" => "неизлечимое безумие",
        "Rationalized" => "рассудок устоял",
        _ => ""
    };
}
