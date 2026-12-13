using KeeperAssistant.Web.Client.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.JSInterop;

namespace KeeperAssistant.Web.Services;

/// <summary>
/// Серверная реализация прикладного API-клиента: используется во время пререндера
/// Auto-страниц (Server-фаза). Пересылает cookies исходного запроса в self-call,
/// чтобы пререндер видел сессию пользователя. В WASM-фазе используется базовый ApiClient.
/// </summary>
public sealed class ServerSideApiClient : ApiClient
{
    public ServerSideApiClient(HttpClient http, IJSRuntime jsRuntime, IHttpContextAccessor httpContextAccessor)
        : base(http, jsRuntime)
    {
        var cookies = httpContextAccessor.HttpContext?.Request.Headers.Cookie.ToString();
        if (!string.IsNullOrEmpty(cookies))
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookies);
        }
    }
}
