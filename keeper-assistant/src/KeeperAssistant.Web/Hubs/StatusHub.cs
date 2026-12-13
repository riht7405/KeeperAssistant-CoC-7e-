using Microsoft.AspNetCore.SignalR;

namespace KeeperAssistant.Web.Hubs;

/// <summary>
/// Фундамент реального времени (ТЗ п. 6). В Фазе 0 хаб служит индикатором соединения:
/// клиент проверяет канал и показывает состояние в нижней панели, а автоматический
/// reconnect (0/2/5/10/30 с) демонстрирует устойчивость к обрывам связи.
/// Синхронизация холста, акторов, бросков и чата подключается поверх SignalR в Фазах 1–3.
/// </summary>
public sealed class StatusHub(ILogger<StatusHub> logger) : Hub
{
    /// <summary>Проверка канала: клиент отправляет ping, сервер возвращает метку времени.</summary>
    public Task<DateTimeOffset> Ping() => Task.FromResult(DateTimeOffset.UtcNow);

    public override Task OnConnectedAsync()
    {
        logger.LogDebug("SignalR: новое подключение {ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogDebug("SignalR: отключение {ConnectionId} ({Reason})", Context.ConnectionId, exception?.Message ?? "по инициативе клиента");
        return base.OnDisconnectedAsync(exception);
    }
}
