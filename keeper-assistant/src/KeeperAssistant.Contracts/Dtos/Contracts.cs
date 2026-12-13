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
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MemberDto> Members,
    IReadOnlyList<InviteDto>? Invites);

public sealed record CreateCampaignRequest(string Name, string? Description, string Setting);

public sealed record CreateInviteRequest(string Role, int? ExpiresInDays);
