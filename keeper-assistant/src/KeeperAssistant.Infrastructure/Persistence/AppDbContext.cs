using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace KeeperAssistant.Infrastructure.Persistence;

/// <summary>
/// Основной контекст БД (SQLite). База контента Книги Хранителя — отдельный файл/контекст
/// (ContentDbContext), добавляется в Фазе 4; схемы не смешиваются (ТЗ п. 9).
///
/// Фаза 0: пользователи, кампании, участники, приглашения.
/// Фаза 1+: Actor (pc/npc/monster), Scene, CanvasObject, Handout, DiceRoll и т.д.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Campaign> Campaigns => Set<Campaign>();

    public DbSet<CampaignMember> CampaignMembers => Set<CampaignMember>();

    public DbSet<CampaignInvite> CampaignInvites => Set<CampaignInvite>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
