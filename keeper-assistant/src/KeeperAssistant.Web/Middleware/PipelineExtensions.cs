using Microsoft.AspNetCore.Antiforgery;

namespace KeeperAssistant.Web.Middleware;

public static class PipelineExtensions
{
    /// <summary>Базовые защитные заголовки (ТЗ п. 7 «Безопасность»). CSP вводится в последующих фазах.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var response = context.Response;
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            await next();
        });
    }

    /// <summary>
    /// Паттерн SPA (документация ASP.NET Core «Antiforgery with JavaScript»): на GET-запросах
    /// выдаём читаемую из JS cookie XSRF-TOKEN, содержащую RequestToken. WASM-клиент читает
    /// её и отправляет в заголовке X-XSRF-TOKEN для изменяющих API-вызовов; пара
    /// (cookie-токен антифоргери, RequestToken) валидируется криптографически.
    /// </summary>
    public static IApplicationBuilder UseXsrfCookie(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            if (HttpMethods.IsGet(context.Request.Method) && !context.Response.HasStarted)
            {
                var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
                var tokens = antiforgery.GetAndStoreTokens(context);
                if (!string.IsNullOrEmpty(tokens.RequestToken))
                {
                    context.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken, new CookieOptions
                    {
                        HttpOnly = false,
                        SameSite = SameSiteMode.Strict,
                        IsEssential = true
                    });
                }
            }
            await next();
        });
    }
}
