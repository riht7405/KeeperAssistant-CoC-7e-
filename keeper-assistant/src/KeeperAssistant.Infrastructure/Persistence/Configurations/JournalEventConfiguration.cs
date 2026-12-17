using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class JournalEventConfiguration : IEntityTypeConfiguration<JournalEvent>
{
    public void Configure(EntityTypeBuilder<JournalEvent> builder)
    {
        builder.ToTable("journal_events");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Kind).HasMaxLength(24).IsRequired();

        builder.Property(e => e.PayloadJson).HasMaxLength(8192);

        builder.HasOne(e => e.Campaign)
            .WithMany()
            .HasForeignKey(e => e.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => new { e.CampaignId, e.CreatedAt });

        builder.HasIndex(e => e.RollId);

        builder.HasIndex(e => e.ActorId);
    }
}
