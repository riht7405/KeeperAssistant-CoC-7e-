using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KeeperAssistant.Infrastructure.Persistence;

/// <summary>
/// Фабрика контекста для инструментов EF Core (dotnet ef migrations/add …) без запуска веб-хоста.
/// Рантайм-подключение настраивается в Program.cs веб-проекта.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var databasePath = KeeperPaths.ResolveDatabasePath();
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;

        return new AppDbContext(options);
    }
}
