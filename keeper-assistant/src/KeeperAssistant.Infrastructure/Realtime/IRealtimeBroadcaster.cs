namespace KeeperAssistant.Infrastructure.Realtime;

/// <summary>Вид изменения актора для широковещательного события SignalR.</summary>
public enum ActorChangeKind
{
    Created = 1,
    Updated = 2,
    Deleted = 3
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
}
