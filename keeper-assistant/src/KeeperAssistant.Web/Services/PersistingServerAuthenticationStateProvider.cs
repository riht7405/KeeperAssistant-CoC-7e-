using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using System.Security.Claims;

namespace KeeperAssistant.Web.Services;

/// <summary>
/// Серверный провайдер состояния аутентификации Blazor Web App:
/// — статический SSR: берёт пользователя из HttpContext;
/// — Server-интерактивность: получает пользователя circuit через IHostEnvironmentAuthenticationStateProvider
///   (Blazor-хост устанавливает состояние при подключении соединения SignalR);
/// — пререндер страниц с WASM-интерактивностью: сериализует UserInfoDto в PersistentComponentState,
///   чтобы WASM-клиент мгновенно получил личность без дополнительного запроса (решение №1 ревью).
/// </summary>
public sealed class PersistingServerAuthenticationStateProvider :
    AuthenticationStateProvider,
    IHostEnvironmentAuthenticationStateProvider,
    IDisposable
{
    private static readonly Task<AuthenticationState> AnonymousState =
        Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));

    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly PersistentComponentState? _persistentComponentState;
    private readonly PersistingComponentStateSubscription? _persistenceSubscription;
    private Task<AuthenticationState>? _currentAuthenticationState;

    public PersistingServerAuthenticationStateProvider(IServiceProvider serviceProvider)
    {
        _httpContextAccessor = serviceProvider.GetRequiredService<IHttpContextAccessor>();
        _persistentComponentState = serviceProvider.GetService<PersistentComponentState>();
        if (_persistentComponentState is not null)
        {
            _persistenceSubscription = _persistentComponentState.RegisterOnPersisting(
                PersistAuthenticationState, RenderMode.InteractiveWebAssembly);
        }
    }

    public void SetAuthenticationState(Task<AuthenticationState> authenticationStateTask) =>
        _currentAuthenticationState = authenticationStateTask;

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (_currentAuthenticationState is not null)
        {
            return _currentAuthenticationState;
        }

        var httpUser = _httpContextAccessor.HttpContext?.User;
        if (httpUser?.Identity?.IsAuthenticated == true)
        {
            return Task.FromResult(new AuthenticationState(httpUser));
        }

        return AnonymousState;
    }

    private async Task PersistAuthenticationState()
    {
        var state = await GetAuthenticationStateAsync();
        var user = state.User;
        if (user.Identity?.IsAuthenticated != true || _persistentComponentState is null)
        {
            return;
        }

        var info = new UserInfoDto(
            UserId: user.FindFirstValue(ClaimTypes.NameIdentifier),
            DisplayName: user.Identity?.Name,
            IsGuest: user.HasClaim("guest", "1"));

        _persistentComponentState.PersistAsJson(AuthStateKeys.PersistedUser, info);
    }

    public void Dispose() => _persistenceSubscription?.Dispose();
}
