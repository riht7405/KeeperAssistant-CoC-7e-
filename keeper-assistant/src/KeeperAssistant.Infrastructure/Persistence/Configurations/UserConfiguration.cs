using KeeperAssistant.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KeeperAssistant.Infrastructure.Persistence.Configurations;

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Email).HasMaxLength(254);

        // Гости не имеют email: уникальность только среди зарегистрированных (частичный индекс SQLite).
        builder.HasIndex(u => u.Email).IsUnique().HasFilter("\"Email\" IS NOT NULL");

        builder.Property(u => u.PasswordHash).HasMaxLength(512);

        builder.Property(u => u.DisplayName).HasMaxLength(64).IsRequired();

        builder.Property(u => u.AvatarPath).HasMaxLength(512);

        builder.HasMany(u => u.Memberships)
            .WithOne(m => m.User)
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
