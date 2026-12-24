using System.Threading.RateLimiting;
using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Infrastructure.Files;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Infrastructure.Services;
using KeeperAssistant.Web.Client.Services;
using KeeperAssistant.Web.Components;
using KeeperAssistant.Web.Endpoints;
using KeeperAssistant.Web.Hubs;
using KeeperAssistant.Web.Middleware;
using KeeperAssistant.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ── Каталог данных: один файл SQLite рядом с приложением (ТЗ п. 9, п. 0.6) ──
var databasePath = KeeperPaths.ResolveDatabasePath(builder.Configuration);
Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

// ── Blazor Web App с Auto-интерактивностью ──
// Архитектурное решение №1 (Architecture Review): страница мгновенно отрисовывается на сервере,
// затем фоново загружается WASM-клиент; при обрыве связи WASM продолжает работать локально.
// SignalR-синхронизация и офлайн-очередь действий подключаются в последующих фазах.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents();

// ── Аутентификация: локальные cookie-сессии (ТЗ п. 0.4) ──
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, PersistingServerAuthenticationStateProvider>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "keeper_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
        // Для fetch-запросов из WASM — 401 вместо редиректа.
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

// Ключи защиты данных — в каталоге данных: cookie-сессии переживают перезапуск процесса
// и не сбрасываются при обновлении сборки.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(KeeperPaths.ResolveDataDirectory(builder.Configuration), "keys")))
    .SetApplicationName("KeeperAssistant");

// ── Antiforgery: заголовок X-XSRF-TOKEN для fetch-запросов из WASM (паттерн SPA) ──
// Читаемую cookie XSRF-TOKEN с RequestToken выдаёт middleware UseXsrfCookie (PipelineExtensions).
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "keeper_xsrf";
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.HeaderName = "X-XSRF-TOKEN";
});

// ── EF Core + SQLite (ТЗ п. 0.2). Фабрика контекста — для сервисов Blazor и миграций. ──
builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));

// ── Прикладные сервисы (Фаза 0: аутентификация, кампании; Фаза 1: акторы, портреты) ──
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<CampaignService>();
builder.Services.AddScoped<InviteService>();
builder.Services.AddScoped<ActorService>();
// Фаза 2: движок бросков 7e, предложения бросков, журнал с откатом vitals (ТЗ п. 4.5–4.7).
builder.Services.AddScoped<RollService>();
// Фаза 3: бесконечный холст (ТЗ п. 4.3) и локальное хранилище его изображений.
builder.Services.AddScoped<CanvasService>();
builder.Services.AddSingleton<ICanvasFileStore>(new CanvasFileStore(KeeperPaths.ResolveDataDirectory(builder.Configuration)));
// Локальное хранилище портретов (ТЗ п. 9 «Файлы»): data/uploads/actors в каталоге данных.
builder.Services.AddSingleton<IActorFileStore>(new ActorFileStore(KeeperPaths.ResolveDataDirectory(builder.Configuration)));
// Реальное время: слой данных уведомляет через интерфейс, хаб рассылает группе кампании.
builder.Services.AddSingleton<IRealtimeBroadcaster, SignalrRealtimeBroadcaster>();

// ── Клиентский API: используется WASM-клиентом и серверной стороной Auto-страниц.
// Серверная реализация пересылает cookies исходного запроса при self-call во время пререндера.
builder.Services.AddScoped(sp =>
    new HttpClient { BaseAddress = new Uri(sp.GetRequiredService<NavigationManager>().BaseUri) });
builder.Services.AddScoped<ApiClient, ServerSideApiClient>();
builder.Services.AddScoped<ConnectionStatusService>();
// Фаза 1: фреймворк поверхностей рабочего пространства и канал реального времени
// (в Server-фазе канал не открывается — CampaignRealtimeService сам проверяет браузер).
builder.Services.AddScoped<WorkspaceUiState>();
builder.Services.AddScoped<CampaignRealtimeService>();
// Фаза 2: офлайн-очередь бросков (Server-фаза её не наполняет, но инъекция нужна разметке).
builder.Services.AddScoped<OfflineRollQueue>();

// ── SignalR: фундамент реального времени (синхронизация холста, броски, чат — последующие фазы).
// Хаб статуса уже сейчас демонстрирует устойчивость к обрывам: авто-reconnect с нарастающей задержкой.
builder.Services.AddSignalR();

// ── Ограничение частоты запросов к аутентификации (защита от перебора паролей, ТЗ п. 7) ──
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

var app = builder.Build();

// ── Конвейер запросов ──
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// Без UseHttpsRedirection: приложение самохостится по HTTP в локальной сети / mesh-VPN (ТЗ п. 7);
// HTTPS добавляется туннелем (Cloudflare Tunnel) или reverse-proxy — настройкой, не кодом.
app.UseSecurityHeaders();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.UseXsrfCookie();

app.MapStaticAssets();
app.MapAccountEndpoints();
app.MapApiEndpoints();
app.MapActorEndpoints();
app.MapRollEndpoints();
app.MapCanvasEndpoints();
app.MapHub<StatusHub>("/hubs/status");
app.MapHub<CampaignHub>("/hubs/campaign");
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(KeeperAssistant.Web.Client._Imports).Assembly);

// ── Фаза 0: автоматическое применение миграций при старте ──
await DbInitializer.InitializeAsync(app.Services);

app.Run();
