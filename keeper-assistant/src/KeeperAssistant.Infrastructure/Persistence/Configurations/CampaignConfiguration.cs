using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class CampaignConfiguration : IEntityTypeConfiguration<Campaign>
{
    public void Configure(EntityTypeBuilder<Campaign> builder)
    {
        builder.ToTable("campaigns");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Name).HasMaxLength(128).IsRequired();

        builder.Property(c => c.Description).HasMaxLength(2048);

        builder.Property(c => c.Setting).HasMaxLength(64);

        builder.Property(c => c.AccessPasswordHash).HasMaxLength(512);

        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);

        // Архитектурное решение №3 (Architecture Review): гибкие настройки — JSON-колонка SQLite.
        builder.OwnsOne(c => c.Options, options =>
        {
            options.ToJson();
        });

        builder.HasOne(c => c.Owner)
            .WithMany()
            .HasForeignKey(c => c.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(c => c.Members)
            .WithOne(m => m.Campaign)
            .HasForeignKey(m => m.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Invites)
            .WithOne(i => i.Campaign)
            .HasForeignKey(i => i.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => c.OwnerId);

        builder.HasIndex(c => c.Status);
    }
}
