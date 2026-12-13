using KeeperAssistant.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace KeeperAssistant.Tests;

/// <summary>
/// In-memory SQLite с общей открытой шиной соединения: каждый вызов фабрики
/// возвращает НОВЫЙ контекст (как в рантайме), но схема и данные общие.
/// </summary>
public sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly List<AppDbContext> _contexts = [];

    public TestDb()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        Context = new AppDbContext(_options);
        Context.Database.EnsureCreated();
        _contexts.Add(Context);
    }

    /// <summary>Долгоживущий контекст для подготовки/проверки данных из теста.</summary>
    public AppDbContext Context { get; }

    public IDbContextFactory<AppDbContext> Factory => new PerCallContextFactory(this);

    private AppDbContext CreateContext()
    {
        var context = new AppDbContext(_options);
        _contexts.Add(context);
        return context;
    }

    public void Dispose()
    {
        foreach (var context in _contexts)
        {
            context.Dispose();
        }
        _connection.Dispose();
    }

    private sealed class PerCallContextFactory(TestDb owner) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => owner.CreateContext();

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(owner.CreateContext());
    }
}
