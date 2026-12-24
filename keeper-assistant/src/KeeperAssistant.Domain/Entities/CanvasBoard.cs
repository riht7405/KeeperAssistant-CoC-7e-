using KeeperAssistant.Domain.Enums;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Доска холста кампании (ТЗ п. 5: Canvas — «холст кампании: состояние, настройки
/// сетки/слоёв»). Одна доска на кампанию; объекты — в таблице canvas_objects.
/// Позиция камеры (pan/zoom) — личное состояние пользователя, хранится в localStorage
/// клиента и в БД не пишется.
/// </summary>
public sealed class CanvasBoard
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CampaignId { get; set; }

    public Campaign Campaign { get; set; } = null!;

    /// <summary>Показывать сетку (опционально, ТЗ п. 4.3).</summary>
    public bool GridVisible { get; set; } = true;

    /// <summary>Шаг сетки в мировых пикселях.</summary>
    public int GridSize { get; set; } = 40;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<CanvasObject> Objects { get; set; } = [];
}
