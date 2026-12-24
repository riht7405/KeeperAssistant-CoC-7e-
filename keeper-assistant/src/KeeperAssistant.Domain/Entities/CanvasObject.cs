using KeeperAssistant.Domain.Enums;
using KeeperAssistant.Domain.Models;

namespace KeeperAssistant.Domain.Entities;

/// <summary>
/// Объект холста (ТЗ п. 5: CanvasObject — «тип, данные, позиция, размер, z-index,
/// видимость, автор, заблокирован»). Специфичные для типа данные (текст заметки,
/// цвет фигуры, привязка токена к актору, путь изображения, концы связи) —
/// в JSON-колонке Data: архитектурное решение №3 (Architecture Review), состав
/// полей меняется без миграций.
/// Для фигур «линия/стрелка» Points хранит абсолютные координаты концов,
/// X/Y/W/H — описывающий прямоугольник.
/// </summary>
public sealed class CanvasObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid BoardId { get; set; }

    public CanvasBoard Board { get; set; } = null!;

    public CanvasObjectType Type { get; set; } = CanvasObjectType.Note;

    public double X { get; set; }

    public double Y { get; set; }

    public double W { get; set; } = 200;

    public double H { get; set; } = 120;

    /// <summary>Порядок по вертикали: больше — выше; клиент создаёт объекты с Z = max+1.</summary>
    public int Z { get; set; }

    /// <summary>Гибкие данные объекта — JSON-колонка.</summary>
    public CanvasObjectData Data { get; set; } = new();

    /// <summary>Хранитель открыл объект игрокам (ТЗ п. 4.3: «показать игрокам / скрыть»).</summary>
    public bool VisibleToPlayers { get; set; }

    /// <summary>Заблокирован от перемещения и изменения размера (ТЗ п. 4.3).</summary>
    public bool Locked { get; set; }

    public Guid? CreatedBy { get; set; }

    /// <summary>Снимок имени автора на момент создания (для контекстного меню).</summary>
    public string? CreatedByName { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
