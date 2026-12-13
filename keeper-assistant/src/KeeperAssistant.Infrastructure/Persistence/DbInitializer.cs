using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KeeperAssistant.Infrastructure.Persistence;

/// <summary>
/// Автоматическое применение миграций при старте (ТЗ п. 0.6: self-contained запуск одной командой).
/// WAL-режим включается один раз и сохраняется в файле БД — устойчивость к одновременным
/// запросам Хранителя и игроков.
/// </summary>
public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var logger = services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("KeeperAssistant.DbInitializer");

        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync();

        // MigrateAsync идемпотентен: применяет только недостающие миграции.
        await db.Database.MigrateAsync();

        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        var dataSource = db.Database.GetDbConnection().DataSource;
        logger.LogInformation("База данных готова (миграции применены): {DataSource}", dataSource);
    }
}
