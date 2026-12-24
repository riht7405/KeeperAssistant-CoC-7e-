using KeeperAssistant.Contracts.Dtos;
using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Infrastructure.Persistence;
using KeeperAssistant.Infrastructure.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Claims;

namespace KeeperAssistant.Web.Hubs;

/// <summary>
/// Хаб реального времени кампании (Фаза 1): присутствие участников и мгновенные
/// уведомления об изменениях акторов (ТЗ п. 6: изменения HP/SAN/состояний отражаются
/// у всех, кому положено видеть, задержка не более 200 мс).
///
/// Приватность: в эфир уходят только идентификаторы — каждый клиент сам запрашивает
/// у API свою, очищенную по ролям, копию данных. Подключение в группу требует
/// активного членства в кампании (проверка на подключении и при переподключении —
/// Auto-режим восстанавливает соединение тем же cookie-сеансом).
/// </summary>
[Authorize]
public sealed class CampaignHub(
    IDbContextFactory<AppDbContext> dbFactory,
    ILogger<CampaignHub> logger) : Hub
{
    /// <summary>Имя группы SignalR для кампании.</summary>
    public static string GroupName(Guid campaignId) => $"campaign:{campaignId}";

    /// <summary>Отслеживание онлайн-участников: campaignId → (connectionId → userId).</summary>
    private static readonly Dictionary<Guid, Dictionary<string, Guid>> Presence = new();
    private static readonly object PresenceLock = new();

    public override async Task OnConnectedAsync()
    {
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var campaignId = ParseCampaignId();

        if (userId is null || campaignId is null || !await IsMemberAsync(userId, campaignId.Value))
        {
            // Не участник: разрываем соединение вместо молчаливой группы без событий.
            Context.Abort();
            return;
        }

        var groupId = GroupName(campaignId.Value);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupId);

        Guid[] online;
        lock (PresenceLock)
        {
            var members = Presence.TryGetValue(campaignId.Value, out var dict) ? dict : Presence[campaignId.Value] = [];
            members[Context.ConnectionId] = Guid.Parse(userId);
            online = members.Values.Distinct().ToArray();
        }

        // Новичку — снимок присутствия; группе — событие о входе.
        // Разрыв соединения на середине рукопожатия не должен заваливать подключение (ТЗ п. 6).
        try
        {
            await Clients.Caller.SendAsync("presence", new PresenceDto(online), Context.ConnectionAborted);
            await Clients.OthersInGroup(groupId).SendAsync("memberPresence", new PresenceChangeDto(Guid.Parse(userId), Online: true), Context.ConnectionAborted);
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("CampaignHub: приветствие отменено — соединение закрыто ({ConnectionId})", Context.ConnectionId);
        }

        logger.LogDebug("CampaignHub: пользователь {UserId} в кампании {CampaignId} ({ConnectionId})", userId, campaignId, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var campaignId = ParseCampaignId();
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (campaignId is not null && userId is not null)
        {
            bool lastOfUser;
            Guid parsedUserId = Guid.Parse(userId);

            lock (PresenceLock)
            {
                lastOfUser = false;
                if (Presence.TryGetValue(campaignId.Value, out var members))
                {
                    members.Remove(Context.ConnectionId);
                    lastOfUser = !members.Values.Contains(parsedUserId);
                    if (members.Count == 0) Presence.Remove(campaignId.Value);
                }
            }

            if (lastOfUser)
            {
                try
                {
                    await Clients.Group(GroupName(campaignId.Value))
                        .SendAsync("memberPresence", new PresenceChangeDto(parsedUserId, Online: false), Context.ConnectionAborted);
                }
                catch (OperationCanceledException)
                {
                    // Соединение уже закрывается: «офлайн»-рассылка отменена — присутствие
                    // расходится по другим подключениям этого же пользователя (ТЗ п. 6).
                    logger.LogDebug("CampaignHub: офлайн-рассылка отменена ({ConnectionId})", Context.ConnectionId);
                }
            }
        }

        logger.LogDebug("CampaignHub: отключение {ConnectionId} ({Reason})", Context.ConnectionId, exception?.Message ?? "по инициативе клиента");
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Переподключение (авто-reconnect WASM-клиента): снова проверяем членство.</summary>
    public async Task JoinCampaign(string campaignId)
    {
        if (Guid.TryParse(campaignId, out var id)
            && Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId
            && await IsMemberAsync(userId, id))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(id));
        }
    }

    // ── Фаза 3: эфемерные кадры холста (ТЗ п. 6: синхронизация позиций и курсоров) ──

    /// <summary>
    /// Живое перетаскивание объектов: промежуточные позиции рассылаются остальным
    /// участникам как превью и в БД не пишутся — итоговая геометрия сохраняется
    /// через API (POST /canvas/…/update) и разносится canvasChanged. Ограничение
    /// размера батча — защита от разгона эфира недобросовестным клиентом.
    /// </summary>
    public async Task SendCanvasPreview(CanvasPreviewDto preview)
    {
        if (preview.Items.Count > 64) return;

        var campaignId = ParseCampaignId();
        if (campaignId is null) return;

        await Clients.OthersInGroup(GroupName(campaignId.Value))
            .SendAsync("canvasPreview", preview, Context.ConnectionAborted);
    }

    /// <summary>Курсор участника: позиция в мировых координатах + выделение (подсветка, ТЗ п. 4.3).</summary>
    public async Task SendCursor(CanvasCursorDto cursor)
    {
        var campaignId = ParseCampaignId();
        if (campaignId is null) return;

        // Имя и идентификатор берём из клейма сессии, а не из payload — клиент не может представиться другим.
        var name = Context.User?.FindFirstValue(ClaimTypes.Name) ?? "участник";
        var fixedCursor = cursor with { Name = name, UserId = ParseUserId() ?? cursor.UserId };

        await Clients.OthersInGroup(GroupName(campaignId.Value))
            .SendAsync("canvasCursor", fixedCursor, Context.ConnectionAborted);
    }

    private Guid? ParseUserId() =>
        Guid.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private Guid? ParseCampaignId() =>
        Guid.TryParse(Context.GetHttpContext()?.Request.Query["campaignId"].FirstOrDefault(), out var id) ? id : null;

    private async Task<bool> IsMemberAsync(string userId, Guid campaignId)
    {
        if (!Guid.TryParse(userId, out var id)) return false;

        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.CampaignMembers
            .AnyAsync(m => m.CampaignId == campaignId && m.UserId == id);
    }
}
