using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using KeeperAssistant.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;

namespace KeeperAssistant.Web.Endpoints;

/// <summary>
/// Формы аутентификации (ТЗ п. 0.4). Страницы отправляют обычные HTML-формы (browser-native POST)
/// с антифоргери-токеном; эндпоинты валидируют токен, выполняют логику и делают redirect
/// (POST → 302 → GET), что надёжно работает и в Server-интерактивности, и после WASM-переключения.
/// </summary>
public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account").RequireRateLimiting("auth");

        group.MapPost("/register", RegisterAsync);
        group.MapPost("/login", LoginAsync);
        group.MapPost("/logout", LogoutAsync);
        group.MapPost("/join", JoinAsync);

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        HttpContext http, AuthService auth, IAntiforgery antiforgery)
    {
        await antiforgery.ValidateRequestAsync(http);
        var form = await http.Request.ReadFormAsync();

        var result = await auth.RegisterAsync(
            form["email"].ToString(),
            form["password"].ToString(),
            form["displayName"].ToString());

        if (!result.Succeeded)
        {
            return Results.Redirect($"/register?error={Uri.EscapeDataString(result.ErrorCode!)}");
        }

        await AuthSignIn.SignInAsync(http, result.User!);
        return Results.Redirect(AuthSignIn.SafeLocalUrl(form["returnUrl"].ToString()) ?? "/campaigns");
    }

    private static async Task<IResult> LoginAsync(
        HttpContext http, AuthService auth, IAntiforgery antiforgery)
    {
        await antiforgery.ValidateRequestAsync(http);
        var form = await http.Request.ReadFormAsync();

        var user = await auth.ValidateCredentialsAsync(
            form["email"].ToString(),
            form["password"].ToString());

        if (user is null)
        {
            return Results.Redirect("/login?error=bad_credentials");
        }

        await AuthSignIn.SignInAsync(http, user);
        return Results.Redirect(AuthSignIn.SafeLocalUrl(form["returnUrl"].ToString()) ?? "/campaigns");
    }

    private static async Task<IResult> LogoutAsync(HttpContext http, IAntiforgery antiforgery)
    {
        await antiforgery.ValidateRequestAsync(http);
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Redirect("/");
    }

    private static async Task<IResult> JoinAsync(
        HttpContext http, InviteService invites, AuthService auth,
        IRealtimeBroadcaster broadcaster, IAntiforgery antiforgery)
    {
        await antiforgery.ValidateRequestAsync(http);
        var form = await http.Request.ReadFormAsync();

        var token = form["token"].ToString().Trim();
        var accessPassword = form["accessPassword"].ToString();
        var joinUrl = $"/join/{Uri.EscapeDataString(token)}";

        // Уже аутентифицированный пользователь вступает текущим аккаунтом.
        if (http.User.Identity?.IsAuthenticated == true)
        {
            var userIdText = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdText, out var userId))
            {
                return Results.Redirect("/login?error=bad_session");
            }

            var join = await invites.JoinAsync(userId, token, accessPassword);
            if (!join.Succeeded)
            {
                return Results.Redirect($"{joinUrl}?error={Uri.EscapeDataString(join.ErrorCode!)}");
            }

            await NotifyCampaignAboutNewMemberAsync(broadcaster, join);
            return Results.Redirect($"/campaigns/{join.Campaign!.Id}");
        }

        // Простой режим без регистрации: создаём гостевой аккаунт (ТЗ п. 0.4).
        var displayName = form["displayName"].ToString();
        var created = await auth.CreateGuestAsync(displayName);
        if (!created.Succeeded)
        {
            return Results.Redirect($"{joinUrl}?error={Uri.EscapeDataString(created.ErrorCode!)}");
        }

        var guest = created.User!;
        var guestJoin = await invites.JoinAsync(guest.Id, token, accessPassword);
        if (!guestJoin.Succeeded)
        {
            // Вход не состоялся — убираем гостя без членств, чтобы не плодить записи.
            await auth.DeleteUserAsync(guest.Id);
            return Results.Redirect($"{joinUrl}?error={Uri.EscapeDataString(guestJoin.ErrorCode!)}");
        }

        await AuthSignIn.SignInAsync(http, guest);
        await NotifyCampaignAboutNewMemberAsync(broadcaster, guestJoin);
        return Results.Redirect($"/campaigns/{guestJoin.Campaign!.Id}");
    }

    /// <summary>Новый участник вступил (не повторный вход) — все клиенты кампании мгновенно
    /// перечитывают состав (ТЗ п. 4.15, 6). Повторное вступление не тревожит никого.</summary>
    private static Task NotifyCampaignAboutNewMemberAsync(IRealtimeBroadcaster broadcaster, JoinResult join) =>
        join.Campaign is not null && !join.AlreadyMember
            ? broadcaster.CampaignChangedAsync(join.Campaign.Id)
            : Task.CompletedTask;
}
