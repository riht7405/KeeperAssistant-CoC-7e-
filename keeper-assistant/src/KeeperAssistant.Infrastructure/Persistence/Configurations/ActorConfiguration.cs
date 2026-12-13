using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class ActorConfiguration : IEntityTypeConfiguration<Actor>
{
    public void Configure(EntityTypeBuilder<Actor> builder)
    {
        builder.ToTable("actors");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Name).HasMaxLength(128).IsRequired();

        builder.Property(a => a.Type).HasConversion<string>().HasMaxLength(16);

        builder.Property(a => a.PortraitPath).HasMaxLength(256);

        builder.Property(a => a.SourceTemplate).HasMaxLength(64);

        builder.Property(a => a.KeeperNotes).HasMaxLength(8192);

        builder.Property(a => a.PlayerNotes).HasMaxLength(8192);

        // ── Архитектурное решение №3 (Architecture Review): гибкие данные актора —
        //    JSON-колонки SQLite (EF Core ToJson). Состав полей меняется без миграций. ──
        builder.OwnsOne(a => a.Stats, stats =>
        {
            stats.ToJson();
        });

        builder.OwnsOne(a => a.Skills, skills =>
        {
            skills.ToJson();
            // Навыки «название → значение»: EF транслирует запросы по элементам
            // коллекции в json_extract — доп. таблиц и JOIN не требуется.
            skills.OwnsMany(s => s.Entries);
        });

        builder.OwnsOne(a => a.Gear, gear =>
        {
            gear.ToJson();
            gear.OwnsMany(g => g.Weapons);
        });

        builder.OwnsOne(a => a.Narrative, narrative =>
        {
            narrative.ToJson();
            narrative.Property(n => n.Biography).HasMaxLength(8192);
            narrative.Property(n => n.Appearance).HasMaxLength(4096);
            narrative.Property(n => n.Ideology).HasMaxLength(4096);
            narrative.Property(n => n.SignificantPeople).HasMaxLength(4096);
            narrative.Property(n => n.MeaningfulLocations).HasMaxLength(4096);
        });

        builder.HasOne(a => a.Campaign)
            .WithMany(c => c.Actors)
            .HasForeignKey(a => a.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        // Удаление гостевого аккаунта отвязывает сыщика, но не удаляет его.
        builder.HasOne(a => a.Player)
            .WithMany()
            .HasForeignKey(a => a.PlayerId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(a => a.CampaignId);

        builder.HasIndex(a => new { a.CampaignId, a.Type });
    }
}
