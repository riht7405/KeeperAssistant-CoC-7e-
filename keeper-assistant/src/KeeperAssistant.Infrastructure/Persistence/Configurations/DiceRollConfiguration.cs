using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class DiceRollConfiguration : IEntityTypeConfiguration<DiceRoll>
{
    public void Configure(EntityTypeBuilder<DiceRoll> builder)
    {
        builder.ToTable("dice_rolls");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.ActorName).HasMaxLength(128);

        builder.Property(r => r.TargetName).HasMaxLength(160);

        builder.Property(r => r.TargetKey).HasMaxLength(160);

        builder.Property(r => r.Expression).HasMaxLength(64);

        builder.Property(r => r.Reason).HasMaxLength(512);

        builder.Property(r => r.BreakdownJson).HasMaxLength(2048);

        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(16);

        builder.Property(r => r.Difficulty).HasConversion<string>().HasMaxLength(12);

        builder.Property(r => r.SuccessLevelValue).HasConversion<string?>().HasMaxLength(12);

        builder.Property(r => r.SanOutcomeValue).HasConversion<string>().HasMaxLength(20);

        builder.HasOne(r => r.Campaign)
            .WithMany()
            .HasForeignKey(r => r.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.Author)
            .WithMany()
            .HasForeignKey(r => r.AuthorId)
            .OnDelete(DeleteBehavior.Cascade);

        // Удаление актора не стирает историю бросков: ActorName — снимок, ActorId обнуляется.
        builder.HasOne(r => r.Actor)
            .WithMany()
            .HasForeignKey(r => r.ActorId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(r => new { r.CampaignId, r.CreatedAt });

        builder.HasIndex(r => r.SuggestionId);

        builder.HasIndex(r => r.OpposedGroupId);
    }
}
