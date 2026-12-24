namespace KeeperAssistant.Infrastructure.Realtime;

/// <summary>Вид изменения актора для широковещательного события SignalR.</summary>
public enum ActorChangeKind
{
    Created = 1,
    Updated = 2,
    Deleted = 3
}

/// <summary>Вид изменения холста (ТЗ п. 6: синхронизация объектов, позиций, видимости).</summary>
public enum CanvasChangeKind
{
    /// <summary>Объекты созданы или изменены — клиенты дозапрашивают их у API.</summary>
    Upsert = 1,

    /// <summary>Объекты удалены (идентификаторы уходят в payload).</summary>
    Delete = 2,

    /// <summary>Полная пересинхронизация доски (сетка, импорт, откат) — клиенты перечитывают холст.</summary>
    Resync = 3
}

/// <summary>
/// Толчок реального времени из слоя инфраструктуры (ТЗ п. 6: изменения HP/SAN/состояний
/// мгновенно отражаются у всех, кому положено видеть). Интерфейс объявлен в Infrastructure,
/// реализация на IHubContext&lt;CampaignHub&gt; — в Web: слой не знает о SignalR-транспорте.
/// Полезная нагрузка содержит только идентификаторы: каждый клиент сам перезапрашивает
/// данные у API и получает свою, очищенную по ролям, версию — секретные поля не гуляют
/// по эфиру (ТЗ п. 7: разграничение прав на уровне API).
/// </summary>
public interface IRealtimeBroadcaster
{
    /// <summary>Изменение актора кампании: список/окна акторов обновляются у всех участников.</summary>
    Task ActorChangedAsync(Guid campaignId, Guid actorId, ActorChangeKind kind, CancellationToken ct = default);

    /// <summary>Изменение кампании (настройки, реквизиты): участники перечитывают данные,
    /// чтобы новые правила (видимость листов, удача) применились без перезахода.</summary>
    Task CampaignChangedAsync(Guid campaignId, CancellationToken ct = default);

    /// <summary>Новый бросок или запись журнала (ТЗ п. 4.5–4.7): участники перечитывают
    /// журнал и предложения у API — каждый получает свою, очищенную по ролям, копию
    /// (скрытые броски не раскрывают значения другим участникам).</summary>
    Task RollsChangedAsync(Guid campaignId, CancellationToken ct = default);

    /// <summary>Предложение броска создано/изменено/исполнено/отменено (ТЗ п. 4.6):
    /// карточки у игроков и список Хранителя обновляются мгновенно.</summary>
    Task SuggestionsChangedAsync(Guid campaignId, CancellationToken ct = default);

    /// <summary>Изменение объектов холста (ТЗ п. 6, Фаза 3): клиенты дозапрашивают
    /// изменившиеся объекты у API — каждый получает свою, очищенную по ролям, версию
    /// (скрытые от игроков объекты в их выборку не попадают).</summary>
    Task CanvasObjectsChangedAsync(Guid campaignId, CanvasChangeKind kind, IReadOnlyList<Guid> objectIds, CancellationToken ct = default);
}
