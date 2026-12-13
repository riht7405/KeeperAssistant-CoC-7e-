using Microsoft.Extensions.Configuration;

namespace KeeperAssistant.Infrastructure.Persistence;

/// <summary>
/// Каталог данных приложения: файл SQLite, ключи защиты данных (cookie-сессий),
/// позже — загруженные изображения и резервные копии. Разрешается так:
/// 1) переменная окружения KEEPER_DATA_DIR;
/// 2) конфигурация Keeper:DataDirectory;
/// 3) по умолчанию — подкаталог data рядом с исполняемым файлом.
/// </summary>
public static class KeeperPaths
{
    public const string DataDirectoryEnvVar = "KEEPER_DATA_DIR";

    public static string ResolveDataDirectory(IConfiguration? configuration = null)
    {
        var configured = Environment.GetEnvironmentVariable(DataDirectoryEnvVar);
        configured = string.IsNullOrWhiteSpace(configured) ? configuration?["Keeper:DataDirectory"] : configured;

        if (string.IsNullOrWhiteSpace(configured))
        {
            // AppContext.BaseDirectory надёжен и для dotnet run, и для self-contained single-file публикации.
            configured = Path.Combine(AppContext.BaseDirectory, "data");
        }

        return Path.GetFullPath(configured);
    }

    public static string ResolveDatabasePath(IConfiguration? configuration = null)
    {
        var fileName = configuration?["Keeper:DatabaseFileName"];
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "keeper.db";
        return Path.Combine(ResolveDataDirectory(configuration), fileName);
    }
}
