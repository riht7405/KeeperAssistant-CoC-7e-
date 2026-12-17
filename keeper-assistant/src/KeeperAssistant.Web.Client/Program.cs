using KeeperAssistant.Web.Client.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components;

// WASM-контейнер Blazor Web App (Auto-режим).
// Корневой компонент и Routes живут в серверном проекте; здесь регистрируются
// сервисы, доступные только на клиенте: провайдер аутентификации, API-клиент,
// служба состояния SignalR-соединения.
var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, CookieAuthenticationStateProvider>();

builder.Services.AddScoped(sp =>
{
    var navigation = sp.GetRequiredService<NavigationManager>();
    return new HttpClient { BaseAddress = new Uri(navigation.BaseUri) };
});
builder.Services.AddScoped<ApiClient>();
builder.Services.AddScoped<ConnectionStatusService>();
// Фаза 1: фреймворк поверхностей рабочего пространства (окна/панели/модалки)
// и канал реального времени кампании.
builder.Services.AddScoped<WorkspaceUiState>();
builder.Services.AddScoped<CampaignRealtimeService>();
// Фаза 2: офлайн-очередь бросков — при обрыве связи действия переотправляются
// при восстановлении (решение №1 из Architecture Review).
builder.Services.AddScoped<OfflineRollQueue>();

await builder.Build().RunAsync();
