using System.Text.Json;

namespace KeeperAssistant.Contracts.Dtos;

/// <summary>Объект холста. Data — гибкий JSON конкретного типа (заметка, фигура, токен…).</summary>
public sealed record CanvasObjectDto(
    Guid Id,
    string Type,
    double X,
    double Y,
    double W,
    double H,
    int Z,
    bool VisibleToPlayers,
    bool Locked,
    Guid? CreatedBy,
    string? Author,
    JsonElement Data,
    DateTimeOffset UpdatedAt);

/// <summary>Права вызывающего на холст кампании (рассчитаны сервером по ролям и настройкам).</summary>
public sealed record CanvasPermissionsDto(
    /// <summary>Хранитель: полное управление, включая флаги видимости, блокировку и импорт.</summary>
    bool CanManage,
    /// <summary>Может создавать заметки/тексты/изображения и менять свои объекты.</summary>
    bool CanCreateContent,
    /// <summary>Может двигать токен своего сыщика (привязанный игрок, ТЗ п. 4.3).</summary>
    bool CanMoveOwnToken,
    /// <summary>Участник холста (наблюдатель видит, но ничего не меняет).</summary>
    bool CanView);

/// <summary>Состояние холста кампании: сетка, права и видимые вызывающему объекты.</summary>
public sealed record CanvasBoardDto(
    Guid CampaignId,
    bool GridVisible,
    int GridSize,
    CanvasPermissionsDto Permissions,
    IReadOnlyList<CanvasObjectDto> Objects);

/// <summary>Создание объекта: идентификатор генерирует клиент — операция идемпотентна,
/// холст работает оптимистично и переживает повтор при восстановлении связи.</summary>
public sealed record CanvasCreateRequest(
    Guid Id,
    string Type,
    double X,
    double Y,
    double W,
    double H,
    int Z,
    JsonElement Data);

/// <summary>Точечное обновление объекта: null — поле не меняется. Видимость и блокировка — Хранитель.</summary>
public sealed record CanvasUpdateRequest(
    double? X,
    double? Y,
    double? W,
    double? H,
    int? Z,
    JsonElement? Data,
    bool? VisibleToPlayers,
    bool? Locked);

/// <summary>Перемещение нескольких объектов одним жестом (мультивыделение).</summary>
public sealed record CanvasMoveRequest(IReadOnlyList<Guid> Ids, double Dx, double Dy);

/// <summary>Настройки сетки доски — Хранитель (ТЗ п. 4.3: «сетка с настройкой шага и видимости»).</summary>
public sealed record CanvasGridRequest(bool GridVisible, int GridSize);

/// <summary>Импорт холста из JSON (экспорт того же формата) — Хранитель: замена всей доски.</summary>
public sealed record CanvasImportRequest(
    bool GridVisible,
    int GridSize,
    IReadOnlyList<CanvasObjectDto> Objects);

/// <summary>Эфемерный кадр перетаскивания (в эфир SignalR, в БД не пишется).</summary>
public sealed record CanvasPreviewItemDto(Guid Id, double X, double Y, double W, double H);

public sealed record CanvasPreviewDto(IReadOnlyList<CanvasPreviewItemDto> Items, IReadOnlyList<Guid> SelectedIds);

/// <summary>Курсор участника для индикаторов совместной работы (ТЗ п. 4.3).</summary>
public sealed record CanvasCursorDto(Guid UserId, string Name, double X, double Y, IReadOnlyList<Guid> SelectedIds);

/// <summary>Событие «объекты холста изменились»: клиенты дозапрашивают их у API
/// (идентификаторы вместо содержимого — приватность, как у actorChanged).</summary>
public sealed record CanvasChangedDto(string Kind, IReadOnlyList<Guid> ObjectIds);

/// <summary>Ответ удаления: сам объект и связи, оборванные вместе с ним.</summary>
public sealed record DeletedCanvasDto(IReadOnlyList<Guid> Removed);

/// <summary>Результат загрузки изображения: путь для Data.ImagePath и исходное имя.</summary>
public sealed record CanvasUploadResultDto(string Path, string? FileName);
