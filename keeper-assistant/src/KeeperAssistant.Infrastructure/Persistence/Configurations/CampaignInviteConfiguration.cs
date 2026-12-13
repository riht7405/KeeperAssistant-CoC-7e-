using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class CampaignInviteConfiguration : IEntityTypeConfiguration<CampaignInvite>
{
    public void Configure(EntityTypeBuilder<CampaignInvite> builder)
    {
        builder.ToTable("campaign_invites");

        builder.HasKey(i => i.Id);

        builder.Property(i => i.Token).HasMaxLength(64).IsRequired();

        // Токен — секрет: lookup по нему происходит на каждый вход по ссылке.
        builder.HasIndex(i => i.Token).IsUnique();

        builder.Property(i => i.Role)
            .HasConversion<string>()
            .HasMaxLength(16);
    }
}
