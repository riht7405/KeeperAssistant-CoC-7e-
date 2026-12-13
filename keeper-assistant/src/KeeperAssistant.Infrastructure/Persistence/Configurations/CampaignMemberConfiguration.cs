using KeeperAssistant.Domain.Entities;
using KeeperAssistant.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class CampaignMemberConfiguration : IEntityTypeConfiguration<CampaignMember>
{
    public void Configure(EntityTypeBuilder<CampaignMember> builder)
    {
        builder.ToTable("campaign_members");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.Role)
            .HasConversion<string>()
            .HasMaxLength(16);

        // Один пользователь не может дважды состоять в одной кампании.
        builder.HasIndex(m => new { m.CampaignId, m.UserId }).IsUnique();

        builder.HasIndex(m => m.UserId);
    }
}
