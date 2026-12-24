namespace KeeperAssistant.Infrastructure.Files;

/// <summary>Файл изображения холста: содержимое, тип и размер.</summary>
public sealed record CanvasImageFile(Stream Content, string ContentType, long Length);

/// <summary>
/// Хранилище изображений холста (ТЗ п. 4.3: изображения — загрузка с диска,
/// drag-and-drop, буфер обмена): data/uploads/canvas/{fileId}.{ext} в каталоге данных.
/// Путь в БД — только «uploads/canvas/…»; выдача — GET /api/canvas/files/{fileId}
/// с проверкой аутентификации.
/// </summary>
public interface ICanvasFileStore
{
    /// <summary>Сохранить изображение; возвращает относительный путь для Data.ImagePath.</summary>
    Task<string> SaveImageAsync(Guid fileId, byte[] content, string contentType, CancellationToken ct = default);

    CanvasImageFile? Open(string relativePath);

    void Delete(string relativePath);
}

public sealed class CanvasFileStore : ICanvasFileStore
{
    private static readonly Dictionary<string, string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
        ["image/svg+xml"] = ".svg"
    };

    public const long MaxLength = 5 * 1024 * 1024; // 5 МБ: карты крупнее портретов, но офлайн-диск не безразмерный

    private readonly string _root;

    public CanvasFileStore(string dataDirectory)
    {
        _root = Path.Combine(dataDirectory, "uploads", "canvas");
        Directory.CreateDirectory(_root);
    }

    public static string? NormalizeContentType(string? contentType) =>
        contentType is null ? null : AllowedExtensions.Keys.FirstOrDefault(k =>
            k.Equals(contentType.Split(';')[0].Trim(), StringComparison.OrdinalIgnoreCase));

    public async Task<string> SaveImageAsync(Guid fileId, byte[] content, string contentType, CancellationToken ct = default)
    {
        var extension = AllowedExtensions.TryGetValue(contentType, out var ext) ? ext : ".png";
        var fileName = fileId + extension;
        await File.WriteAllBytesAsync(Path.Combine(_root, fileName), content, ct);
        return $"uploads/canvas/{fileName}";
    }

    public CanvasImageFile? Open(string relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (fullPath is null || !File.Exists(fullPath)) return null;

        var contentType = AllowedExtensions
            .FirstOrDefault(pair => pair.Value.Equals(Path.GetExtension(fullPath), StringComparison.OrdinalIgnoreCase))
            .Key ?? "application/octet-stream";

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new CanvasImageFile(stream, contentType, stream.Length);
    }

    public void Delete(string relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (fullPath is not null && File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    /// <summary>Только пути внутри uploads/canvas: без «..» и обратных слэшей.</summary>
    private string? ResolvePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        if (!relativePath.StartsWith("uploads/canvas/", StringComparison.Ordinal)) return null;
        if (relativePath.Contains("..") || relativePath.Contains('\\')) return null;

        var fullPath = Path.GetFullPath(Path.Combine(_root, relativePath["uploads/canvas/".Length..]));
        return fullPath.StartsWith(Path.GetFullPath(_root), StringComparison.Ordinal) ? fullPath : null;
    }
}
