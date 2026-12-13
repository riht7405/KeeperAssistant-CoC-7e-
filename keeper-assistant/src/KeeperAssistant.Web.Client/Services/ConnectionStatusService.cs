using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Web.Client.Services;

public enum ConnectionState
{
    Connecting,
    Connected,
    Reconnecting,
    Disconnected
}

/// <summary>
/// Состояние канала SignalR (хаб /hubs/status). Автоматический reconnect
/// 0/2/5/10/30 с демонстрирует устойчивость к обрывам связи (ТЗ п. 6, решение №1
/// Architecture Review): соединение переживает кратковременные потери, а WASM-клиент
/// продолжает работать локально, пока связь восстанавливается.
/// </summary>
public sealed class ConnectionStatusService(
    NavigationManager navigation,
    ILogger<ConnectionStatusService> logger) : IAsyncDisposable
{
    private HubConnection? _hub;

    public ConnectionState State { get; private set; } = ConnectionState.Connecting;

    public string? LastError { get; private set; }

    public event Action? Changed;

    public async Task StartAsync()
    {
        if (_hub is not null) return;

        logger.LogInformation("ConnectionStatusService.StartAsync: старт");
        _hub = new HubConnectionBuilder()
            .WithUrl(CombineUrl(navigation.BaseUri, "hubs/status"))
            .WithAutomaticReconnect(
            [
                TimeSpan.Zero,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(30)
            ])
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Debug))
            .Build();

        _hub.Reconnecting += error =>
        {
            LastError = error?.Message;
            SetState(ConnectionState.Reconnecting);
            return Task.CompletedTask;
        };

        _hub.Reconnected += _ =>
        {
            LastError = null;
            SetState(ConnectionState.Connected);
            return Task.CompletedTask;
        };

        _hub.Closed += error =>
        {
            LastError = error?.Message;
            SetState(ConnectionState.Disconnected);
            return Task.CompletedTask;
        };

        try
        {
            await _hub.StartAsync();
            SetState(ConnectionState.Connected);
            logger.LogInformation("SignalR: канал статуса установлен");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetState(ConnectionState.Disconnected);
            logger.LogWarning("SignalR: не удалось установить канал статуса: {Message}", ex.Message);
        }
    }

    private static string CombineUrl(string baseUri, string relative) =>
        baseUri.TrimEnd('/') + "/" + relative;

    private void SetState(ConnectionState state)
    {
        State = state;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub is not null)
        {
            try
            {
                await _hub.DisposeAsync();
            }
            catch
            {
                // игнорируем ошибки завершения соединения
            }
        }
    }
}
