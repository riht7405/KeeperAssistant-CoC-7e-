using KeeperAssistant.Contracts.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;

namespace KeeperAssistant.Web.Client.Services;

/// <summary>
/// WASM-провайдер состояния аутентификации (Auto-режим, решение №1 из Architecture Review):
/// 1) быстрый путь — информация о пользователе, пререндеренная сервером (PersistentComponentState);
/// 2) фоновое обновление через GET /api/auth/me, чтобы поймать изменившуюся сессию.
/// </summary>
public sealed class CookieAuthenticationStateProvider : AuthenticationStateProvider
{
    private static readonly ClaimsPrincipal AnonymousPrincipal = new(new ClaimsIdentity());

    private readonly ApiClient _api;
    private readonly PersistentComponentState? _persistentState;
    private ClaimsPrincipal _user = AnonymousPrincipal;
    private bool _initialized;

    public CookieAuthenticationStateProvider(ApiClient api, IServiceProvider services)
    {
        _api = api;
        // В WASM-хосте PersistentComponentState предоставляет пререндеренное состояние;
        // сервис может отсутствовать в будущих версиях хостинга — защищаемся через GetService.
        _persistentState = services.GetService<PersistentComponentState>();
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (!_initialized)
        {
            _initialized = true;

            if (_persistentState is not null &&
                _persistentState.TryTakeFromJson<UserInfoDto>(AuthStateKeys.PersistedUser, out var persisted) &&
                persisted?.UserId is not null)
            {
                _user = persisted.ToPrincipal();
            }

            // Фоновое обновление: пререндеренное состояние могло устареть.
            _ = RefreshAsync();
        }

        return new AuthenticationState(_user);
    }

    /// <summary>Обновляет состояние из API и уведомляет подписчиков (после входа/выхода).</summary>
    public async Task RefreshAsync()
    {
        var info = await _api.GetMeAsync();
        var principal = info.UserId is null ? AnonymousPrincipal : info.ToPrincipal();
        _user = principal;
        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(_user)));
    }

    public void SetUser(UserInfoDto? info)
    {
        _user = info?.UserId is null ? AnonymousPrincipal : info.ToPrincipal();
        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(_user)));
    }
}

/// <summary>Маппинг UserInfoDto в ClaimsPrincipal (клиентская сторона).</summary>
public static class UserInfoDtoExtensions
{
    public static ClaimsPrincipal ToPrincipal(this UserInfoDto info)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, info.UserId!),
            new(ClaimTypes.Name, info.DisplayName ?? ""),
            new("guest", info.IsGuest ? "1" : "0")
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "keeper-cookie"));
    }
}
