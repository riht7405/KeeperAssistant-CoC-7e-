using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Infrastructure.Realtime;
using KeeperAssistant.Web.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Web.Services;

/// <summary>
/// Мост Infrastructure → SignalR: сервисы слоя данных уведомляют о изменениях акторов,
/// хаб рассылает событие группе кампании (реализация IRealtimeBroadcaster).
/// В эфир — только идентификаторы; содержимое клиенты берут у API с очисткой по ролям.
/// </summary>
public sealed class SignalrRealtimeBroadcaster(IHubContext<CampaignHub> hub, ILogger<SignalrRealtimeBroadcaster> logger)
    : IRealtimeBroadcaster
{
    public async Task ActorChangedAsync(Guid campaignId, Guid actorId, ActorChangeKind kind, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(CampaignHub.GroupName(campaignId))
                .SendAsync("actorChanged", new ActorChangedDto(actorId, kind.ToString()), ct);
        }
        catch (Exception ex)
        {
            // Толчок уведомлений не ломает основную операцию: клиенты также обновляются
            // при следующем открытии списка (фолбэк на pull-модель).
            logger.LogWarning(ex, "Не удалось разослать actorChanged ({ActorId}) кампании {CampaignId}", actorId, campaignId);
        }
    }

    public async Task CampaignChangedAsync(Guid campaignId, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(CampaignHub.GroupName(campaignId)).SendAsync("campaignChanged", ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось разослать campaignChanged кампании {CampaignId}", campaignId);
        }
    }

    public async Task RollsChangedAsync(Guid campaignId, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(CampaignHub.GroupName(campaignId)).SendAsync("rollsChanged", ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось разослать rollsChanged кампании {CampaignId}", campaignId);
        }
    }

    public async Task SuggestionsChangedAsync(Guid campaignId, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(CampaignHub.GroupName(campaignId)).SendAsync("suggestionsChanged", ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось разослать suggestionsChanged кампании {CampaignId}", campaignId);
        }
    }
}
