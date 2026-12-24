using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class CanvasBoardConfiguration : IEntityTypeConfiguration<CanvasBoard>
{
    public void Configure(EntityTypeBuilder<CanvasBoard> builder)
    {
        builder.ToTable("canvas_boards");

        builder.HasKey(b => b.Id);

        // Одна доска на кампанию (ТЗ п. 5: Canvas — холст кампании).
        builder.HasIndex(b => b.CampaignId).IsUnique();

        builder.Property(b => b.GridSize).HasColumnType("INTEGER");

        builder.HasOne(b => b.Campaign)
            .WithOne()
            .HasForeignKey<CanvasBoard>(b => b.CampaignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(b => b.Objects)
            .WithOne(o => o.Board)
            .HasForeignKey(o => o.BoardId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CanvasObjectConfiguration : IEntityTypeConfiguration<CanvasObject>
{
    public void Configure(EntityTypeBuilder<CanvasObject> builder)
    {
        builder.ToTable("canvas_objects");

        builder.HasKey(o => o.Id);

        builder.Property(o => o.Type).HasConversion<string>().HasMaxLength(16);

        builder.Property(o => o.CreatedByName).HasMaxLength(128);

        // ── Архитектурное решение №3: гибкие данные объекта — JSON-колонка ──
        builder.OwnsOne(o => o.Data, data =>
        {
            data.ToJson();
            data.Property(d => d.Text).HasMaxLength(4096);
            data.Property(d => d.Title).HasMaxLength(128);
            data.Property(d => d.Color).HasMaxLength(32);
            data.Property(d => d.Stroke).HasMaxLength(32);
            data.Property(d => d.Shape).HasMaxLength(16);
            data.Property(d => d.FileName).HasMaxLength(128);
            data.Property(d => d.ImagePath).HasMaxLength(256);
        });

        builder.HasIndex(o => o.BoardId);

        builder.HasIndex(o => new { o.BoardId, o.Type });
    }
}
