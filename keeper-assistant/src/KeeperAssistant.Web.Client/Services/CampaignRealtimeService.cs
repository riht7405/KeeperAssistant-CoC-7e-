using KeeperAssistant.Contracts.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Web.Client.Services;

/// <summary>
/// Канал реального времени кампании (ТЗ п. 6, Фаза 1.8): присутствие участников и
/// мгновенные уведомления об изменениях акторов. Подключается только из WASM
/// (OperatingSystem.IsBrowser): в Server-фазе пререндера каналы не открываются.
/// Авто-reconnect 0/2/5/10/30 с — устойчивость к обрывам (решение №1 Architecture Review).
/// </summary>
public sealed class CampaignRealtimeService(
    NavigationManager navigation,
    ILogger<CampaignRealtimeService> logger) : IAsyncDisposable
{
    private HubConnection? _hub;

    public ConnectionState State { get; private set; } = ConnectionState.Connecting;

    /// <summary>Событие: изменился актор (создан/обновлён/удалён) — идентификатор в payload.</summary>
    public event Action<ActorChangedDto>? ActorChanged;

    /// <summary>Событие: снимок онлайн-состава кампании (при подключении).</summary>
    public event Action<PresenceDto>? PresenceSnapshot;

    /// <summary>Событие: один участник вошёл в сеть или вышел.</summary>
    public event Action<PresenceChangeDto>? PresenceChanged;

    /// <summary>Событие: изменилась кампания (настройки) — перечитать кампанию и списки.</summary>
    public event Action? CampaignChanged;

    /// <summary>Событие: новый бросок или запись журнала (Фаза 2, ТЗ п. 4.5–4.7) —
    /// перечитать журнал, предложения и списки акторов (vitals могли измениться).</summary>
    public event Action? RollsChanged;

    /// <summary>Событие: предложение броска создано/исполнено/отменено (ТЗ п. 4.6).</summary>
    public event Action? SuggestionsChanged;

    /// <summary>Соединение восстановлено после разрыва — момент переотправки офлайн-очереди.</summary>
    public event Action? Reconnected;

    public event Action? StateChanged;

    public async Task StartAsync(Guid campaignId)
    {
        if (_hub is not null || !OperatingSystem.IsBrowser()) return;

        var url = navigation.BaseUri.TrimEnd('/') + "/hubs/campaign?campaignId=" + campaignId;
        _hub = new HubConnectionBuilder()
            .WithUrl(url)
            .WithAutomaticReconnect(
            [
                TimeSpan.Zero,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(30)
            ])
            .Build();

        _hub.On<ActorChangedDto>("actorChanged", dto => ActorChanged?.Invoke(dto));
        _hub.On<PresenceDto>("presence", dto => PresenceSnapshot?.Invoke(dto));
        _hub.On<PresenceChangeDto>("memberPresence", dto => PresenceChanged?.Invoke(dto));
        _hub.On("campaignChanged", () => CampaignChanged?.Invoke());
        _hub.On("rollsChanged", () => RollsChanged?.Invoke());
        _hub.On("suggestionsChanged", () => SuggestionsChanged?.Invoke());

        _hub.Reconnecting += _ =>
        {
            State = ConnectionState.Reconnecting;
            StateChanged?.Invoke();
            return Task.CompletedTask;
        };

        _hub.Reconnected += _ =>
        {
            State = ConnectionState.Connected;
            StateChanged?.Invoke();
            Reconnected?.Invoke();
            return Task.CompletedTask;
        };

        _hub.Closed += _ =>
        {
            State = ConnectionState.Disconnected;
            StateChanged?.Invoke();
            return Task.CompletedTask;
        };

        try
        {
            await _hub.StartAsync();
            State = ConnectionState.Connected;
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            State = ConnectionState.Disconnected;
            StateChanged?.Invoke();
            logger.LogWarning("Канал кампании не установлен: {Message}", ex.Message);
        }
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
