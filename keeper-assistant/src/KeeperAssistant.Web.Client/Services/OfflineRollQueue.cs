using System.Text.Json;
using Microsoft.JSInterop;

namespace KeeperAssistant.Web.Client.Services;

/// <summary>Отложенное действие: POST-запрос прикладного API, не отправившийся из-за обрыва связи.</summary>
public sealed record QueuedRollAction(string Id, string Method, string Url, string? JsonBody, DateTimeOffset CreatedAt);

/// <summary>
/// Офлайн-очередь бросков (решение №1 Architecture Review, ТЗ п. 6: устойчивость к
/// кратковременным обрывам). Когда самостоятельный бросок или исполнение предложения
/// не уходит из-за сети, действие сохраняется в localStorage и переотправляется при
/// восстановлении связи. Сервер остаётся источником истины: повторное исполнение
/// предложения отвергается (already_executed), и клиент молча выкидывает дубликат.
/// </summary>
public sealed class OfflineRollQueue(IJSRuntime js, ILogger<OfflineRollQueue> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string? _storageKey;
    private List<QueuedRollAction> _queue = [];

    /// <summary>Число отложенных действий — индикатор в нижней панели.</summary>
    public int PendingCount => _queue.Count;

    public event Action? Changed;

    public string StorageKeyFor(Guid campaignId, Guid userId) => $"ka:offlinequeue:{campaignId}:{userId}";

    /// <summary>Загрузить очередь из localStorage (только в браузере).</summary>
    public async Task LoadAsync(Guid campaignId, Guid userId)
    {
        _storageKey = StorageKeyFor(campaignId, userId);
        _queue = [];

        if (!OperatingSystem.IsBrowser()) return;

        try
        {
            var raw = await js.InvokeAsync<string?>("kaStorage.get", _storageKey);
            if (string.IsNullOrWhiteSpace(raw)) return;
            _queue = JsonSerializer.Deserialize<List<QueuedRollAction>>(raw, Json) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogWarning("Офлайн-очередь не прочитана: {Message}", ex.Message);
            _queue = [];
        }

        Changed?.Invoke();
    }

    /// <summary>Поставить действие в очередь (сбой сети); дубликаты не складываются.</summary>
    public async Task<bool> EnqueueAsync(string method, string url, object? body)
    {
        if (_storageKey is null) return false;

        var json = body is null ? null : JsonSerializer.Serialize(body, Json);
        var fingerprint = $"{method} {url} {json}";
        if (_queue.Any(q => $"{q.Method} {q.Url} {q.JsonBody}" == fingerprint)) return false;

        _queue.Add(new QueuedRollAction(Guid.NewGuid().ToString("N"), method, url, json, DateTimeOffset.UtcNow));
        await PersistAsync();
        return true;
    }

    /// <summary>
    /// Переотправить всё при восстановлении связи. 2xx и 4xx — действие закрыто
    /// (4xx означает отказ сервера: дубликат, права, истёкшее предложение); сетевые
    /// сбои и 5xx остаются в очереди до следующей попытки.
    /// </summary>
    public async Task<int> FlushAsync(Func<string, string, string?, Task<int>> sender)
    {
        if (_queue.Count == 0) return 0;

        var replayed = 0;
        var kept = new List<QueuedRollAction>();

        foreach (var action in _queue)
        {
            int status;
            try
            {
                status = await sender(action.Method, action.Url, action.JsonBody);
            }
            catch
            {
                kept.Add(action);
                continue;
            }

            if (status is >= 200 and < 300 or >= 400 and < 500)
            {
                replayed++;
            }
            else
            {
                kept.Add(action);
            }
        }

        if (kept.Count != _queue.Count)
        {
            _queue = kept;
            await PersistAsync();
            Changed?.Invoke();
        }

        if (replayed > 0)
        {
            logger.LogInformation("Офлайн-очередь: переотправлено {Count} действий", replayed);
        }

        return replayed;
    }

    public void Reset()
    {
        _queue = [];
        _storageKey = null;
        Changed?.Invoke();
    }

    private async Task PersistAsync()
    {
        if (_storageKey is null || !OperatingSystem.IsBrowser()) return;

        try
        {
            if (_queue.Count == 0)
            {
                await js.InvokeVoidAsync("kaStorage.set", _storageKey, null);
            }
            else
            {
                await js.InvokeVoidAsync("kaStorage.set", _storageKey, JsonSerializer.Serialize(_queue, Json));
            }
        }
        catch
        {
            // localStorage недоступен — очередь живёт только в памяти до перезахода.
        }
    }
}
