using KeeperAssistant.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;

namespace KeeperAssistant.Web.Services;

/// <summary>Выдача cookie-сессии после успешной аутентификации (регистрация/вход/гостевой вход).</summary>
public static class AuthSignIn
{
    public const int SessionDays = 14;

    public static async Task SignInAsync(HttpContext http, User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new("guest", user.IsGuest ? "1" : "0")
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(SessionDays)
            });
    }

    /// <summary>Открытый редирект опасен: принимаем только локальные пути внутри приложения.</summary>
    public static string? SafeLocalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith('/') || url.StartsWith("//")) return null;
        if (url.Contains("://") || url.Contains('\n') || url.Contains('\r')) return null;
        return url;
    }
}
