namespace KeeperAssistant.Infrastructure.Files;

/// <summary>Открытый портрет актора: поток содержимого и MIME-тип.</summary>
public sealed class ActorPortraitFile(Stream content, string contentType, long length)
{
    public Stream Content { get; } = content;

    public string ContentType { get; } = contentType;

    public long Length { get; } = length;
}

/// <summary>
/// Локальное хранилище портретов акторов (ТЗ п. 9 «Файлы»: локальное хранилище,
/// офлайн-режим). Файлы лежат в data/uploads/actors рядом с базой; относительный
/// путь сохраняется в Actor.PortraitPath. Реализация — в Infrastructure, чтобы
/// работать и в тестах (временный каталог), и в self-contained публикации.
/// </summary>
public interface IActorFileStore
{
    /// <summary>Сохранить портрет актора; возвращает относительный путь для PortraitPath.</summary>
    Task<string> SaveActorPortraitAsync(Guid actorId, byte[] content, string contentType, CancellationToken ct = default);

    /// <summary>Удалить портрет (если есть). Не бросает исключений при отсутствии.</summary>
    void DeleteActorPortrait(string? relativePath);

    /// <summary>Открыть портрет на чтение; null — файла нет или путь вне хранилища.</summary>
    ActorPortraitFile? OpenActorPortrait(string? relativePath);
}
