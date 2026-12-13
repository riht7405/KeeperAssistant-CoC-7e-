using KeeperAssistant.Infrastructure.Persistence;

namespace KeeperAssistant.Infrastructure.Files;

/// <summary>Портреты акторов: data/uploads/actors/{actorId}.{ext} в каталоге данных.</summary>
public sealed class ActorFileStore : IActorFileStore
{
    private static readonly Dictionary<string, string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif"
    };

    private readonly string _root;

    public ActorFileStore(string dataDirectory)
    {
        _root = Path.Combine(dataDirectory, "uploads", "actors");
        Directory.CreateDirectory(_root);
    }

    public async Task<string> SaveActorPortraitAsync(Guid actorId, byte[] content, string contentType, CancellationToken ct = default)
    {
        var extension = AllowedExtensions.TryGetValue(contentType, out var ext) ? ext : ".png";
        var fileName = actorId + extension;
        var fullPath = Path.Combine(_root, fileName);

        // Перезаписываем в той же папке: старый файл с другим расширением удаляем.
        foreach (var stale in Directory.EnumerateFiles(_root, actorId + ".*"))
        {
            if (!string.Equals(Path.GetFileName(stale), fileName, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(stale);
            }
        }

        await File.WriteAllBytesAsync(fullPath, content, ct);
        return $"uploads/actors/{fileName}";
    }

    public void DeleteActorPortrait(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (fullPath is not null && File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    public ActorPortraitFile? OpenActorPortrait(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (fullPath is null || !File.Exists(fullPath)) return null;

        var contentType = AllowedExtensions
            .FirstOrDefault(pair => pair.Value.Equals(Path.GetExtension(fullPath), StringComparison.OrdinalIgnoreCase))
            .Key ?? "application/octet-stream";

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new ActorPortraitFile(stream, contentType, stream.Length);
    }

    /// <summary>Только пути внутри хранилища: без "..", строго внутри uploads/actors.</summary>
    private string? ResolvePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        if (!relativePath.StartsWith("uploads/actors/", StringComparison.Ordinal)) return null;
        if (relativePath.Contains("..") || relativePath.Contains('\\')) return null;

        var fullPath = Path.GetFullPath(Path.Combine(_root, relativePath["uploads/actors/".Length..]));
        return fullPath.StartsWith(Path.GetFullPath(_root), StringComparison.Ordinal) ? fullPath : null;
    }
}
