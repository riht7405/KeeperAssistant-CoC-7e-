namespace KeeperAssistant.Domain.Models;

/// <summary>
/// Гибкие данные объекта холста — JSON-колонка SQLite через EF Core ToJson
/// (архитектурное решение №3: новые поля типов холста добавляются без миграций).
/// Значения, не относящиеся к типу объекта, игнорируются отрисовкой.
/// </summary>
public sealed class CanvasObjectData
{
    /// <summary>Текст заметки/метки/раздатки; подпись связи.</summary>
    public string? Text { get; set; }

    /// <summary>Заголовок раздатки или подпись токена.</summary>
    public string? Title { get; set; }

    /// <summary>Цвет фона заметки или заливки фигуры (hex).</summary>
    public string? Color { get; set; }

    /// <summary>Цвет обводки фигуры/линии/связи (hex).</summary>
    public string? Stroke { get; set; }

    /// <summary>Толщина обводки, px.</summary>
    public int StrokeWidth { get; set; } = 2;

    /// <summary>Подтип фигуры: rect | circle | line | arrow.</summary>
    public string? Shape { get; set; }

    /// <summary>Привязка токена к актору (ТЗ п. 4.3: двойной клик открывает карточку).</summary>
    public Guid? ActorId { get; set; }

    /// <summary>Связь: объект-источник.</summary>
    public Guid? FromId { get; set; }

    /// <summary>Связь: объект-приёмник.</summary>
    public Guid? ToId { get; set; }

    /// <summary>Путь изображения в хранилище: uploads/canvas/{fileId}.{ext}.</summary>
    public string? ImagePath { get; set; }

    /// <summary>Исходное имя файла изображения (подсказка/alt).</summary>
    public string? FileName { get; set; }

    /// <summary>Абсолютные координаты концов линии/стрелки: [x1, y1, x2, y2].</summary>
    public double[]? Points { get; set; }

    /// <summary>Размер шрифта текстовой метки, px.</summary>
    public int FontSize { get; set; } = 16;

    /// <summary>Обрезка текстовых данных до разумных пределов (защита от гигантских заметок).</summary>
    public void Clamp()
    {
        if (Text is { Length: > 4096 }) Text = Text[..4096];
        if (Title is { Length: > 128 }) Title = Title[..128];
        if (Color is { Length: > 32 }) Color = Color[..32];
        if (Stroke is { Length: > 32 }) Stroke = Stroke[..32];
        if (Shape is { Length: > 16 }) Shape = Shape[..16];
        if (FileName is { Length: > 128 }) FileName = FileName[..128];
        if (FontSize is < 8 or > 96) FontSize = Math.Clamp(FontSize, 8, 96);
        if (StrokeWidth is < 1 or > 24) StrokeWidth = Math.Clamp(StrokeWidth, 1, 24);
        if (Points is { Length: > 4 }) Points = Points[..4];
    }
}
