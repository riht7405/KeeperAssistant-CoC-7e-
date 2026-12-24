namespace KeeperAssistant.Domain.Enums;

/// <summary>
/// Тип объекта бесконечного холста (ТЗ п. 4.3, 5: image/note/token/shape/connection/text/handout).
/// </summary>
public enum CanvasObjectType
{
    /// <summary>Заметка: текстовый блок с цветным фоном.</summary>
    Note = 1,

    /// <summary>Текстовая метка без фона.</summary>
    Text = 2,

    /// <summary>Изображение (карта, иллюстрация, скриншот).</summary>
    Image = 3,

    /// <summary>Токен — кружок с портретом актора, двойной клик открывает карточку (ТЗ п. 4.3).</summary>
    Token = 4,

    /// <summary>Фигура: прямоугольник, круг, линия, стрелка.</summary>
    Shape = 5,

    /// <summary>Связь между двумя объектами с подписью (как в Obsidian Canvas).</summary>
    Connection = 6,

    /// <summary>Раздаточный материал: заметка, помеченная «показана игрокам» (ТЗ п. 4.3).</summary>
    Handout = 7
}

/// <summary>Машинное имя типа для API и JS-движка.</summary>
public static class CanvasObjectTypeNames
{
    public const string Note = "note";
    public const string Text = "text";
    public const string Image = "image";
    public const string Token = "token";
    public const string Shape = "shape";
    public const string Connection = "connection";
    public const string Handout = "handout";

    public static bool TryParse(string? value, out CanvasObjectType type)
    {
        switch (value?.ToLowerInvariant())
        {
            case Note: type = CanvasObjectType.Note; return true;
            case Text: type = CanvasObjectType.Text; return true;
            case Image: type = CanvasObjectType.Image; return true;
            case Token: type = CanvasObjectType.Token; return true;
            case Shape: type = CanvasObjectType.Shape; return true;
            case Connection: type = CanvasObjectType.Connection; return true;
            case Handout: type = CanvasObjectType.Handout; return true;
            default: type = default; return false;
        }
    }

    public static string Name(CanvasObjectType type) => type switch
    {
        CanvasObjectType.Note => Note,
        CanvasObjectType.Text => Text,
        CanvasObjectType.Image => Image,
        CanvasObjectType.Token => Token,
        CanvasObjectType.Shape => Shape,
        CanvasObjectType.Connection => Connection,
        CanvasObjectType.Handout => Handout,
        _ => Note
    };
}
