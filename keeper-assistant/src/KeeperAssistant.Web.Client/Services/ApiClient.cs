using System.Net.Http.Json;
using System.Text.Json;
using KeeperAssistant.Contracts.Dtos;
using Microsoft.JSInterop;

namespace KeeperAssistant.Web.Client.Services;

/// <summary>Ошибка API с машинным кодом: страницы показывают человекочитаемое описание по коду.</summary>
public sealed class ApiException : Exception
{
    public string Code { get; }
    public int Status { get; }

    public ApiException(string code, int status) : base($"API {status}: {code}")
    {
        Code = code;
        Status = status;
    }
}

/// <summary>
/// HTTP-клиент прикладного API (ТЗ п. 0.5: данные кампаний для WASM-интерфейса).
/// В Auto-режиме код исполняется в двух контейнерах:
/// — WASM (браузер): cookies отправляются автоматически, антифоргери — заголовком X-XSRF-TOKEN;
/// — Server-фаза пререндера: реализация ServerSideApiClient пересылает cookies исходного запроса.
/// </summary>
public class ApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly IJSRuntime _js;
    private bool _xsrfAttached;

    public ApiClient(HttpClient http, IJSRuntime js)
    {
        _http = http;
        _js = js;
    }

    // ── Сессия ──

    public async Task<UserInfoDto> GetMeAsync()
    {
        try
        {
            using var response = await _http.GetAsync("/api/auth/me");
            if (!response.IsSuccessStatusCode) return UserInfoDto.Anonymous;
            return await response.Content.ReadFromJsonAsync<UserInfoDto>(Json) ?? UserInfoDto.Anonymous;
        }
        catch
        {
            return UserInfoDto.Anonymous;
        }
    }

    // ── Кампании ──

    public async Task<List<CampaignSummaryDto>> GetCampaignsAsync()
    {
        using var response = await _http.GetAsync("/api/campaigns");
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new ApiException("unauthorized", 401);
        }
        return await ReadAsync<List<CampaignSummaryDto>>(response);
    }

    public async Task<CampaignSummaryDto> CreateCampaignAsync(CreateCampaignRequest request) =>
        await ReadAsync<CampaignSummaryDto>(await WriteAsync(HttpMethod.Post, "/api/campaigns", request));

    public async Task<CampaignDetailDto> GetCampaignAsync(Guid id) =>
        await ReadAsync<CampaignDetailDto>(await _http.GetAsync($"/api/campaigns/{id}"));

    public async Task ArchiveCampaignAsync(Guid id) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/archive", null));

    public async Task RestoreCampaignAsync(Guid id) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/restore", null));

    public async Task DeleteCampaignAsync(Guid id) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/delete", null));

    // ── Приглашения ──

    public async Task<List<InviteDto>> GetInvitesAsync(Guid id) =>
        await ReadAsync<List<InviteDto>>(await _http.GetAsync($"/api/campaigns/{id}/invites"));

    public async Task<InviteDto> CreateInviteAsync(Guid id, CreateInviteRequest request) =>
        await ReadAsync<InviteDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/invites", request));

    public async Task RevokeInviteAsync(Guid id, Guid inviteId) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/invites/{inviteId}/revoke", null));

    // ── Редактирование кампании (Фаза 1.1) ──

    public async Task UpdateCampaignAsync(Guid id, CampaignEditRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{id}/update", request));

    // ── Акторы (Фаза 1.4–1.8) ──

    public async Task<List<ActorTemplateDto>> GetActorTemplatesAsync() =>
        await ReadAsync<List<ActorTemplateDto>>(await _http.GetAsync("/api/actor-templates"));

    public async Task<List<ActorSummaryDto>> GetActorsAsync(Guid campaignId) =>
        await ReadAsync<List<ActorSummaryDto>>(await _http.GetAsync($"/api/campaigns/{campaignId}/actors"));

    public async Task<ActorSummaryDto> CreateActorAsync(Guid campaignId, CreateActorRequest request) =>
        await ReadAsync<ActorSummaryDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/actors", request));

    public async Task<ActorDetailDto> GetActorAsync(Guid actorId) =>
        await ReadAsync<ActorDetailDto>(await _http.GetAsync($"/api/actors/{actorId}"));

    public async Task UpdateActorAsync(Guid actorId, UpdateActorRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/actors/{actorId}/update", request));

    public async Task<ActorSummaryDto> CloneActorAsync(Guid actorId) =>
        await ReadAsync<ActorSummaryDto>(await WriteAsync(HttpMethod.Post, $"/api/actors/{actorId}/clone", null));

    public async Task DeleteActorAsync(Guid actorId) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/actors/{actorId}/delete", null));

    public async Task BindActorAsync(Guid actorId, BindActorRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/actors/{actorId}/bind", request));

    /// <summary>Портрет актора: multipart-форма с антифоргери-заголовком (ТЗ п. 1.5).</summary>
    public async Task UploadPortraitAsync(Guid actorId, Stream content, string fileName, string contentType)
    {
        await AttachXsrfAsync();
        using var form = new MultipartFormDataContent();
        var streamContent = new StreamContent(content);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(streamContent, "file", fileName);

        using var response = await _http.PostAsync($"/api/actors/{actorId}/portrait", form);
        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response);
        }
    }

    public string PortraitUrl(Guid actorId) => $"/api/actors/{actorId}/portrait";

    // ── Фаза 2: броски, предложения, журнал (ТЗ п. 4.5–4.7) ──

    public async Task<List<JournalEntryDto>> GetJournalAsync(Guid campaignId, string? kind = null, Guid? actorId = null, Guid? authorId = null, int take = 100)
    {
        var query = new List<string>();
        if (kind is not null) query.Add($"kind={Uri.EscapeDataString(kind)}");
        if (actorId is { } a) query.Add($"actorId={a}");
        if (authorId is { } u) query.Add($"authorId={u}");
        query.Add($"take={take}");
        var suffix = query.Count > 0 ? "?" + string.Join("&", query) : "";
        return await ReadAsync<List<JournalEntryDto>>(await _http.GetAsync($"/api/campaigns/{campaignId}/journal{suffix}"));
    }

    public async Task<List<SuggestionDto>> GetSuggestionsAsync(Guid campaignId) =>
        await ReadAsync<List<SuggestionDto>>(await _http.GetAsync($"/api/campaigns/{campaignId}/suggestions"));

    public async Task CreateSuggestionAsync(Guid campaignId, CreateSuggestionRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/suggestions", request));

    public async Task UpdateSuggestionAsync(Guid suggestionId, UpdateSuggestionRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/suggestions/{suggestionId}/update", request));

    public async Task CancelSuggestionAsync(Guid suggestionId) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/suggestions/{suggestionId}/cancel", null));

    public async Task<RollOutcomeDto> ExecuteSuggestionAsync(Guid suggestionId, int luckToSpend = 0) =>
        await ReadAsync<RollOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/suggestions/{suggestionId}/execute", new ExecuteSuggestionRequest(luckToSpend)));

    public async Task<RollOutcomeDto> RollCheckAsync(Guid campaignId, RollCheckRequest request) =>
        await ReadAsync<RollOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/check", request));

    public async Task<RollOutcomeDto> SelfRollAsync(Guid campaignId, SelfRollRequest request) =>
        await ReadAsync<RollOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/self", request));

    public async Task<RollOutcomeDto> FreeRollAsync(Guid campaignId, FreeRollRequest request) =>
        await ReadAsync<RollOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/free", request));

    public async Task<SanOutcomeDto> RollSanityAsync(Guid campaignId, SanRollRequest request) =>
        await ReadAsync<SanOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/sanity", request));

    public async Task<DamageOutcomeDto> RollDamageAsync(Guid campaignId, DamageRollRequest request) =>
        await ReadAsync<DamageOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/damage", request));

    public async Task<OpposedOutcomeDto> RollOpposedAsync(Guid campaignId, OpposedRollRequest request) =>
        await ReadAsync<OpposedOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/rolls/opposed", request));

    public async Task<LuckOutcomeDto> SpendLuckAsync(Guid rollId) =>
        await ReadAsync<LuckOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/rolls/{rollId}/luck", null));

    public async Task<RollOutcomeDto> PushRollAsync(Guid rollId) =>
        await ReadAsync<RollOutcomeDto>(await WriteAsync(HttpMethod.Post, $"/api/rolls/{rollId}/push", null));

    public async Task UndoVitalsAsync(Guid eventId) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/journal/{eventId}/undo", null));

    // ── Фаза 3: бесконечный холст (ТЗ п. 4.3) ──

    public async Task<CanvasBoardDto> GetCanvasAsync(Guid campaignId) =>
        await ReadAsync<CanvasBoardDto>(await _http.GetAsync($"/api/campaigns/{campaignId}/canvas"));

    /// <summary>Дозагрузка изменившихся объектов после canvasChanged (свои, очищенные копии).</summary>
    public async Task<List<CanvasObjectDto>> GetCanvasObjectsAsync(Guid campaignId, IReadOnlyList<Guid> ids)
    {
        var query = string.Join("&", ids.Select(i => $"ids={i}"));
        return await ReadAsync<List<CanvasObjectDto>>(await _http.GetAsync($"/api/campaigns/{campaignId}/canvas/objects?{query}"));
    }

    public async Task<CanvasObjectDto> CreateCanvasObjectAsync(Guid campaignId, CanvasCreateRequest request) =>
        await ReadAsync<CanvasObjectDto>(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/canvas/objects", request));

    public async Task<CanvasObjectDto> UpdateCanvasObjectAsync(Guid objectId, CanvasUpdateRequest request) =>
        await ReadAsync<CanvasObjectDto>(await WriteAsync(HttpMethod.Post, $"/api/canvas/objects/{objectId}/update", request));

    public async Task<List<Guid>> DeleteCanvasObjectAsync(Guid objectId) =>
        (await ReadAsync<DeletedCanvasDto>(await WriteAsync(HttpMethod.Post, $"/api/canvas/objects/{objectId}/delete", null))).Removed.ToList();

    public async Task MoveCanvasObjectsAsync(Guid campaignId, CanvasMoveRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/canvas/move", request));

    public async Task SetCanvasGridAsync(Guid campaignId, CanvasGridRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/canvas/grid", request));

    public async Task ImportCanvasAsync(Guid campaignId, CanvasImportRequest request) =>
        await ReadEmptyAsync(await WriteAsync(HttpMethod.Post, $"/api/campaigns/{campaignId}/canvas/import", request));

    public async Task<string> ExportCanvasAsync(Guid campaignId) =>
        await (await _http.GetAsync($"/api/campaigns/{campaignId}/canvas/export")).Content.ReadAsStringAsync();

    /// <summary>Изображение холста: multipart с антифоргери-заголовком (ТЗ п. 4.3).</summary>
    public async Task<CanvasUploadResultDto> UploadCanvasImageAsync(Guid campaignId, Stream content, string fileName, string contentType)
    {
        await AttachXsrfAsync();
        using var form = new MultipartFormDataContent();
        var streamContent = new StreamContent(content);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(streamContent, "file", fileName);

        using var response = await _http.PostAsync($"/api/campaigns/{campaignId}/canvas/images", form);
        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response);
        }

        return (await response.Content.ReadFromJsonAsync<CanvasUploadResultDto>(Json))!;
    }

    /// <summary>URL выдачи изображения холста (путь из Data.ImagePath).</summary>
    public string CanvasFileUrl(string imagePath) => $"/api/canvas/files/{imagePath["uploads/canvas/".Length..]}";

    // ── Транспорт ──

    /// <summary>
    /// Переотправка действия из офлайн-очереди (решение №1 Architecture Review):
    /// возвращает HTTP-статус вместо выбрасывания исключений — очередь сама решает,
    /// закрывать действие или оставлять до следующей попытки.
    /// </summary>
    public async Task<int> SendRawAsync(string method, string url, string? jsonBody)
    {
        await AttachXsrfAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request);
            return (int)response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return 599; // сеть ещё недоступна — действие остаётся в очереди
        }
    }

    private async Task<HttpResponseMessage> WriteAsync(HttpMethod method, string url, object? body)
    {
        await AttachXsrfAsync();
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }
        return await _http.SendAsync(request);
    }

    private async Task AttachXsrfAsync()
    {
        if (_xsrfAttached) return;
        var token = await _js.InvokeAsync<string>("appInterop.getXsrfToken");
        if (!string.IsNullOrEmpty(token))
        {
            _http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
            _http.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token);
        }
        _xsrfAttached = true;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response);
        }
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task ReadEmptyAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response);
        }
    }

    private static async Task<ApiException> ToExceptionAsync(HttpResponseMessage response)
    {
        string? code = null;
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ApiErrorDto>(Json);
            code = error?.Error;
        }
        catch
        {
            // тело не JSON — оставляем общий код
        }
        return new ApiException(code ?? "unknown", (int)response.StatusCode);
    }
}
