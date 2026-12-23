using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class RollSuggestionConfiguration : IEntityTypeConfiguration<RollSuggestion>
{
    public void Configure(EntityTypeBuilder<RollSuggestion> builder)
    {
        builder.ToTable("roll_suggestions");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.TargetKey).HasMaxLength(160);

        builder.Property(s => s.TargetName).HasMaxLength(160);

        builder.Property(s => s.Reason).HasMaxLength(512);

        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(12);

        builder.Property(s => s.Difficulty).HasConversion<string>().HasMaxLength(12);

        // Вид предложения (обычная проверка / проверка Рассудка) и потери «успех/провал».
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(12);

        builder.Property(s => s.SuccessLoss).HasMaxLength(64);

        builder.Property(s => s.FailLoss).HasMaxLength(64);

        builder.HasOne(s => s.Campaign)
            .WithMany()
            .HasForeignKey(s => s.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(s => s.Actor)
            .WithMany()
            .HasForeignKey(s => s.ActorId)
            .OnDelete(DeleteBehavior.Cascade);

        // Удаление гостевого аккаунта снимает адресата, предложение остаётся «кто первый».
        builder.HasOne(s => s.TargetUser)
            .WithMany()
            .HasForeignKey(s => s.TargetUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(s => s.Roll)
            .WithMany()
            .HasForeignKey(s => s.RollId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(s => new { s.CampaignId, s.Status });
    }
}
