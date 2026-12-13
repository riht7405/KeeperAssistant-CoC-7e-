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

    // ── Транспорт ──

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
