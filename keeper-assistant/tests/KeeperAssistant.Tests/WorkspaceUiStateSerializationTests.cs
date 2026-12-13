using KeeperAssistant.Web.Client.Services;
using System.Text.Json;
using Xunit;

namespace KeeperAssistant.Tests;

/// <summary>Фаза 1.3: раскладка рабочего пространства переживает сериализацию в localStorage.</summary>
public class WorkspaceUiStateSerializationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void WindowInstance_Roundtrips_ThroughLocalStorageJson()
    {
        var window = new WindowInstance(
            "actor:36c777f8-f62b-41dd-b578-d1a106702013",
            Guid.Parse("36c777f8-f62b-41dd-b578-d1a106702013"),
            "Гуль из подвалов склада",
            new WindowGeometry(96, 56, 560, 480),
            z: 1,
            minimized: false);

        var payload = JsonSerializer.Serialize(window, Json);

        var restored = JsonSerializer.Deserialize<WindowInstance>(payload, Json);

        Assert.NotNull(restored);
        Assert.Equal(window.Id, restored!.Id);
        Assert.Equal(window.ActorId, restored.ActorId);
        Assert.Equal("Гуль из подвалов склада", restored.Title);
        Assert.Equal(96, restored.Geometry.X);
        Assert.Equal(560, restored.Geometry.W);
        Assert.Equal(1, restored.Z);
        Assert.False(restored.Minimized);
    }

    /// <summary>Точная форма записи из браузера (ключ ka:workspace:...) восстанавливается.</summary>
    [Fact]
    public void PersistedEnvelope_FromBrowser_RestoresWindows()
    {
        const string payload =
            "{\"left\":true,\"right\":false,\"windows\":[{" +
            "\"id\":\"actor:36c777f8-f62b-41dd-b578-d1a106702013\"," +
            "\"actorId\":\"36c777f8-f62b-41dd-b578-d1a106702013\"," +
            "\"title\":\"\\u0413\\u0443\\u043B\\u044C\"," +
            "\"geometry\":{\"x\":96,\"y\":56,\"w\":560,\"h\":480}," +
            "\"z\":1,\"minimized\":false}]}";

        var envelope = JsonSerializer.Deserialize<PersistedEnvelope>(payload, Json);

        Assert.NotNull(envelope);
        Assert.True(envelope!.Left);
        var win = Assert.Single(envelope.Windows);
        Assert.Equal("Гуль", win.Title);
        Assert.Equal(480, win.Geometry.H);
    }

    private sealed record PersistedEnvelope(bool Left, bool Right, List<WindowInstance> Windows);
}
