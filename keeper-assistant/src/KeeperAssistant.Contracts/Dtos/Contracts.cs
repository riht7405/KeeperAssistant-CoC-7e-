namespace KeeperAssistant.Contracts.Dtos;

/// <summary>Машинные ключи, общие для сервера и WASM-клиента.</summary>
public static class AuthStateKeys
{
    /// <summary>Ключ PersistentComponentState: информация о пользователе, пререндеренная сервером для WASM.</summary>
    public const string PersistedUser = "authstate";
}

/// <summary>Кто выполняет запрос (для WASM-клиента). Анонимный пользователь — оба поля null.</summary>
public sealed record UserInfoDto(string? UserId, string? DisplayName, bool IsGuest)
{
    public static UserInfoDto Anonymous { get; } = new(null, null, false);
}

public sealed record ApiErrorDto(string Error);

public sealed record CampaignSummaryDto(
    Guid Id,
    string Name,
    string? Description,
    string Setting,
    string Role,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record MemberDto(
    Guid UserId,
    string DisplayName,
    string Role,
    bool IsGuest,
    DateTimeOffset JoinedAt);

public sealed record InviteDto(
    Guid Id,
    string Token,
    string Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    bool Revoked);

public sealed record CampaignDetailDto(
    Guid Id,
    string Name,
    string? Description,
    string Setting,
    string Role,
    string Status,
    string Visibility,
    CampaignOptionsDto Options,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MemberDto> Members,
    IReadOnlyList<InviteDto>? Invites,
    bool HasAccessPassword);

public sealed record CreateCampaignRequest(string Name, string? Description, string Setting);

public sealed record CreateInviteRequest(string Role, int? ExpiresInDays);

// ── Фаза 1: редактирование кампании и настройки (ТЗ п. 1.1, 4.1) ──

public sealed record CampaignOptionsDto(
    string Edition,
    string Mortality,
    bool LuckEnabled,
    bool AllowPlayerSelfRolls,
    bool ShareSheetsBetweenPlayers,
    string Visibility,
    string Theme,
    bool AllowPlayerCanvasEdits = false);

/// <summary>null в любом поле — значение не изменяется.
/// AccessPassword: null — пароль не менять; пустая строка — снять пароль;
/// непустая строка — установить новый (ТЗ п. 4.1: опциональный пароль доступа
/// к кампании при входе по ссылке-приглашению).</summary>
public sealed record CampaignEditRequest(
    string? Name,
    string? Description,
    string? Setting,
    CampaignOptionsDto? Options,
    string? AccessPassword = null);

// ── Фаза 1: акторы (ТЗ п. 1.4–1.8, 4.4) ──

public sealed record ActorStatsDto(
    int Str, int Con, int Siz, int Dex, int App, int Int, int Pow, int Edu,
    int Hp, int Mp, int San, int Luck);

/// <summary>Производные параметры, вычисленные сервером из характеристик (Книга Хранителя, 7-я ред.).</summary>
public sealed record ActorDerivedDto(
    int HpMax,
    int MpMax,
    int Dodge,
    string Db,
    int Build,
    int Move);

public sealed record SkillEntryDto(string Name, int Value);

public sealed record WeaponEntryDto(string Name, string Damage, string? Range, string? Notes);

public sealed record ActorGearDto(
    IReadOnlyList<WeaponEntryDto> Weapons,
    IReadOnlyList<string> Equipment,
    IReadOnlyList<string> Abilities,
    IReadOnlyList<string> Spells,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<string> Effects);

public sealed record ActorNarrativeDto(
    string? Biography,
    string? Appearance,
    string? Ideology,
    string? SignificantPeople,
    string? MeaningfulLocations);

/// <summary>Строка в списке акторов: снимок состояния для панелей и карточек.</summary>
public sealed record ActorSummaryDto(
    Guid Id,
    string Type,
    string Name,
    Guid? PlayerUserId,
    string? PlayerName,
    bool IsOwn,
    bool VisibleToPlayers,
    bool PlayerEditable,
    bool HasPortrait,
    ActorStatsDto Stats,
    ActorDerivedDto Derived,
    IReadOnlyList<string> Conditions,
    DateTimeOffset UpdatedAt);

/// <summary>Права вызывающего на актор (рассчитаны сервером по ролям кампании).</summary>
public sealed record ActorPermissionsDto(
    bool CanEdit,
    bool CanClone,
    bool CanDelete,
    bool CanBind);

/// <summary>Полный лист актора. KeeperNotes приходит только Хранителю (иначе null).</summary>
public sealed record ActorDetailDto(
    Guid Id,
    Guid CampaignId,
    string Type,
    string Name,
    Guid? PlayerUserId,
    string? PlayerName,
    bool VisibleToPlayers,
    bool PlayerEditable,
    bool HasPortrait,
    string? SourceTemplate,
    ActorStatsDto Stats,
    ActorDerivedDto Derived,
    IReadOnlyList<SkillEntryDto> Skills,
    ActorGearDto Gear,
    ActorNarrativeDto Narrative,
    string? PlayerNotes,
    string? KeeperNotes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ActorPermissionsDto Permissions);

public sealed record CreateActorRequest(
    string Type,
    string Name,
    string? TemplateId,
    Guid? PlayerUserId,
    ActorStatsDto? Stats);

/// <summary>null — поле не меняется; пустая строка в заметках — очистить.</summary>
public sealed record UpdateActorRequest(
    string? Name,
    ActorStatsDto? Stats,
    IReadOnlyList<SkillEntryDto>? Skills,
    ActorGearDto? Gear,
    ActorNarrativeDto? Narrative,
    string? PlayerNotes,
    string? KeeperNotes,
    bool? VisibleToPlayers,
    bool? PlayerEditable);

public sealed record BindActorRequest(Guid? PlayerUserId);

/// <summary>Базовый шаблон актора (статблоки не передаются: создание — на сервере).</summary>
public sealed record ActorTemplateDto(string Id, string Title, string Type, string Blurb);

// ── Фаза 1: события реального времени (SignalR, ТЗ п. 6) ──

/// <summary>Изменение актора: клиенты перезапрашивают данные у API (свою, очищенную версию).</summary>
public sealed record ActorChangedDto(Guid ActorId, string Kind);

/// <summary>Снимок присутствия: идентификаторы пользователей онлайн в кампании.</summary>
public sealed record PresenceDto(IReadOnlyList<Guid> OnlineUserIds);

public sealed record PresenceChangeDto(Guid UserId, bool Online);
