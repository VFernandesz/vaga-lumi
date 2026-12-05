using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class ProviderCredentialConfiguration : IEntityTypeConfiguration<ProviderCredential>
{
    public void Configure(EntityTypeBuilder<ProviderCredential> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(credential => credential.Id);

        builder.Property(credential => credential.UserId)
            .IsRequired();

        builder.Property(credential => credential.Provider)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(credential => credential.TokenCiphertext)
            .HasMaxLength(ProviderCredential.TokenCiphertextMaxLength)
            .IsRequired();

        builder.Property(credential => credential.KeyVersion)
            .HasMaxLength(ProviderCredential.KeyVersionMaxLength)
            .IsRequired();

        builder.Property(credential => credential.LastValidatedAt)
            .IsRequired();

        // One credential per provider per user. The unique index is what makes that true even if a
        // concurrent request slips past a check-then-write in application code.
        builder.HasIndex(credential => new { credential.UserId, credential.Provider })
            .IsUnique();

        // Deleting the account takes the credentials with it, which is what account deletion in the
        // plan requires. The query filter hides rows but never removes them.
        builder.HasOne<Vaga.Lumi.Domain.Users.User>()
            .WithMany()
            .HasForeignKey(credential => credential.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
