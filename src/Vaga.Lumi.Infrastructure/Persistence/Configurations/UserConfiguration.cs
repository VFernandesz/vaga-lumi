using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(user => user.Id);

        builder.Property(user => user.Email)
            .HasMaxLength(User.EmailMaxLength)
            .IsRequired();

        builder.Property(user => user.ExternalLoginId)
            .HasMaxLength(User.ExternalLoginIdMaxLength)
            .IsRequired();

        builder.Property(user => user.CreatedAt)
            .IsRequired();

        // The allow-list is keyed on the e-mail, so two rows for one address must be impossible at
        // the database level and not only in the code path that writes them.
        builder.HasIndex(user => user.Email)
            .IsUnique();

        builder.HasIndex(user => user.ExternalLoginId)
            .IsUnique();
    }
}
