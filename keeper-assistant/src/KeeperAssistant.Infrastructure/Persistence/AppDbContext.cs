using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace KeeperAssistant.Infrastructure.Persistence;

/// <summary>
/// Основной контекст БД (SQLite). База контента Книги Хранителя — отдельный файл/контекст
/// (ContentDbContext), добавляется в Фазе 4; схемы не смешиваются (ТЗ п. 9).
///
/// Фаза 0: пользователи, кампании, участники, приглашения.
/// Фаза 1: акторы (pc/npc/monster) с гибкими данными в JSON-колонках.
/// Фаза 2+: Scene, CanvasObject, Handout, DiceRoll и т.д.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Campaign> Campaigns => Set<Campaign>();

    public DbSet<CampaignMember> CampaignMembers => Set<CampaignMember>();

    public DbSet<CampaignInvite> CampaignInvites => Set<CampaignInvite>();

    public DbSet<Actor> Actors => Set<Actor>();

    // ── Фаза 2: движок бросков, предложения, журнал (ТЗ п. 5: DiceRoll, RollSuggestion, JournalEvent) ──
    public DbSet<DiceRoll> DiceRolls => Set<DiceRoll>();

    public DbSet<RollSuggestion> RollSuggestions => Set<RollSuggestion>();

    public DbSet<JournalEvent> JournalEvents => Set<JournalEvent>();

    // ── Фаза 3: бесконечный холст (ТЗ п. 5: Canvas, CanvasObject) ──
    public DbSet<CanvasBoard> CanvasBoards => Set<CanvasBoard>();

    public DbSet<CanvasObject> CanvasObjects => Set<CanvasObject>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
