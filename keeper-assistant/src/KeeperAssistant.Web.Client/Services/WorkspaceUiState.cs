using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.JSInterop;

namespace KeeperAssistant.Web.Client.Services;

/// <summary>Координаты и размеры окна в рабочей области.</summary>
public sealed record WindowGeometry(double X, double Y, double W, double H);

/// <summary>Открытое плавающее окно (ТЗ п. 1.3, 4.2: перемещаемое, изменяемое по размеру,
/// сворачиваемое, закрываемое). Состояние переживает перезаход — сохраняется в localStorage.</summary>
public sealed class WindowInstance
{
    public WindowInstance(string id, Guid actorId, string title, WindowGeometry geometry, int z)
    {
        Id = id;
        ActorId = actorId;
        Title = title;
        Geometry = geometry;
        Z = z;
    }

    [JsonConstructor]
    public WindowInstance(string id, Guid actorId, string title, WindowGeometry geometry, int z, bool minimized)
    {
        Id = id;
        ActorId = actorId;
        Title = title;
        Geometry = geometry;
        Z = z;
        Minimized = minimized;
    }

    public string Id { get; init; }

    public Guid ActorId { get; init; }

    public string Title { get; set; } = "";

    public WindowGeometry Geometry { get; set; }

    public int Z { get; set; }

    public bool Minimized { get; set; }
}

/// <summary>Спецификация модального окна: ModalHost переключает набор компонентов по Kind.</summary>
public sealed record ModalSpec(string Kind, Guid? ActorId = null);

/// <summary>
/// Единый фреймворк поверхностей рабочего пространства кампании (ТЗ п. 1.2, 1.3):
/// — плавающие окна листов/карточек акторов: фокус, z-порядок, геометрия;
/// — выдвижные панели слева/справа;
/// — модальные окна (создание актора, настройки кампании, подтверждения).
/// Раскладка сохраняется в localStorage по ключу кампании + пользователь (ТЗ п. 4.2:
/// «состояние рабочего пространства сохраняется между перезаходами»).
/// </summary>
public sealed class WorkspaceUiState(IJSRuntime js) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private string? _storageKey;
    private Task? _persistTask;

    public bool LeftDrawerOpen { get; private set; } = true;
    public bool RightDrawerOpen { get; private set; }

    public IReadOnlyList<WindowInstance> Windows => _windows;
    private readonly List<WindowInstance> _windows = [];

    public ModalSpec? CurrentModal { get; private set; }

    public event Action? Changed;

    private sealed record PersistedState(
        bool Left,
        bool Right,
        List<WindowInstance> Windows);

    // ── Панели ──

    public void ToggleLeftDrawer()
    {
        LeftDrawerOpen = !LeftDrawerOpen;
        RaiseChanged();
        QueuePersist();
    }

    /// <summary>Открыть левую панель без переключения (кнопка «Пригласить» в шапке).</summary>
    public void OpenLeftDrawer()
    {
        if (LeftDrawerOpen) return;

        LeftDrawerOpen = true;
        RaiseChanged();
        QueuePersist();
    }

    public void ToggleRightDrawer()
    {
        RightDrawerOpen = !RightDrawerOpen;
        RaiseChanged();
        QueuePersist();
    }

    /// <summary>Открыть правую панель без переключения (результат броска — в журнале).</summary>
    public void OpenRightDrawer()
    {
        if (RightDrawerOpen) return;

        RightDrawerOpen = true;
        RaiseChanged();
        QueuePersist();
    }

    // ── Модальные окна ──

    public void OpenModal(ModalSpec spec)
    {
        CurrentModal = spec;
        RaiseChanged();
    }

    public void CloseModal()
    {
        CurrentModal = null;
        RaiseChanged();
    }

    // ── Плавающие окна ──

    /// <summary>Открыть лист актора; если окно уже открыто — сфокусировать.</summary>
    public WindowInstance OpenActor(Guid actorId, string title, int widthHint = 780, int heightHint = 620)
    {
        var existing = _windows.FirstOrDefault(w => w.ActorId == actorId);
        if (existing is not null)
        {
            Focus(existing.Id);
            return existing;
        }

        var z = _windows.Count == 0 ? 1 : _windows.Max(w => w.Z) + 1;
        var offset = _windows.Count % 6;
        var window = new WindowInstance(
            $"actor:{actorId}",
            actorId,
            title,
            new WindowGeometry(96 + offset * 34, 56 + offset * 28, widthHint, heightHint),
            z);

        _windows.Add(window);
        Focus(window.Id);
        RaiseChanged();
        QueuePersist();
        return window;
    }

    public void Close(string windowId)
    {
        var removed = _windows.RemoveAll(w => w.Id == windowId) > 0;
        if (removed)
        {
            RaiseChanged();
            QueuePersist();
        }
    }

    public void Focus(string windowId)
    {
        var window = _windows.FirstOrDefault(w => w.Id == windowId);
        if (window is null) return;

        var maxZ = _windows.Count == 0 ? 0 : _windows.Max(w => w.Z);
        if (window.Z == maxZ) return;

        window.Z = maxZ + 1;
        RaiseChanged();
        QueuePersist();
    }

    public void Minimize(string windowId)
    {
        var window = _windows.FirstOrDefault(w => w.Id == windowId);
        if (window is null) return;

        window.Minimized = !window.Minimized;
        RaiseChanged();
        QueuePersist();
    }

    public void RenameActorWindow(Guid actorId, string title)
    {
        var window = _windows.FirstOrDefault(w => w.ActorId == actorId);
        if (window is null || window.Title == title) return;

        window.Title = title;
        RaiseChanged();
        QueuePersist();
    }

    public void CloseActorWindow(Guid actorId) => Close($"actor:{actorId}");

    /// <summary>Итоговая геометрия после перетаскивания/изменения размера (из JSInterop).</summary>
    public void SetGeometry(string windowId, double x, double y, double w, double h)
    {
        var window = _windows.FirstOrDefault(i => i.Id == windowId);
        if (window is null) return;

        window.Geometry = new WindowGeometry(Math.Max(0, x), Math.Max(0, y), Math.Clamp(w, 320, 1400), Math.Clamp(h, 220, 900));
        RaiseChanged();
        QueuePersist();
    }

    // ── Персистентность ──

    /// <summary>Ключ хранилища: раскладка уникальна для пары кампания + пользователь.</summary>
    public string StorageKeyFor(Guid campaignId, Guid userId) => $"ka:workspace:{campaignId}:{userId}";

    /// <summary>Восстановить раскладку (только в браузере; во время пререндера молча пропускается).</summary>
    public async Task LoadPersistedAsync(Guid campaignId, Guid userId)
    {
        _storageKey = StorageKeyFor(campaignId, userId);

        if (!OperatingSystem.IsBrowser()) return;

        try
        {
            var raw = await js.InvokeAsync<string?>("kaStorage.get", _storageKey);
            if (string.IsNullOrWhiteSpace(raw)) return;

            var state = JsonSerializer.Deserialize<PersistedState>(raw, Json);
            if (state is null) return;

            LeftDrawerOpen = state.Left;
            RightDrawerOpen = state.Right;
            _windows.Clear();
            _windows.AddRange(state.Windows
                .Where(w => w.ActorId != Guid.Empty)
                .OrderBy(w => w.Z));
        }
        catch
        {
            // Повреждённая запись раскладки не должна ломать рабочее пространство.
        }

        RaiseChanged();
    }

    /// <summary>Сохранение раскладки — отложенное: частые перетаскивания не заваливают JSInterop,
    /// последняя версия состояния побеждает.</summary>
    private void QueuePersist()
    {
        if (!OperatingSystem.IsBrowser() || _storageKey is null || _persistTask is not null) return;

        _persistTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500);
            }
            finally
            {
                _persistTask = null;
            }

            try
            {
                var key = _storageKey!;
                var state = new PersistedState(LeftDrawerOpen, RightDrawerOpen, _windows.ToList());
                await js.InvokeVoidAsync("kaStorage.set", key, JsonSerializer.Serialize(state, Json));
            }
            catch
            {
                // Раскладка — не критичные данные: ошибки сохранения игнорируем.
            }
        });
    }

    private void RaiseChanged() => Changed?.Invoke();

    public void Dispose() => Changed = null;
}
