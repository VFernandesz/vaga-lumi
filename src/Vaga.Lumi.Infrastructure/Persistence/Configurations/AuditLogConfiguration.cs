using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Auditing;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.UserId)
            .IsRequired();

        // Stored as text, like every other enum here: a trail read months later should say
        // "RebaseTokenRemoved", not "2", and renumbering the enum must not rewrite history.
        builder.Property(entry => entry.Action)
            .HasConversion<string>()
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(entry => entry.TargetId)
            .HasMaxLength(AuditLog.TargetIdMaxLength);

        builder.Property(entry => entry.IpAddress)
            .HasMaxLength(AuditLog.IpAddressMaxLength);

        builder.Property(entry => entry.At)
            .IsRequired();

        // The trail is read newest-first for one user at a time, which is the only access pattern
        // it has.
        builder.HasIndex(entry => new { entry.UserId, entry.At })
            .IsDescending(false, true);

        // Deleting the account deletes its trail. The alternative — keeping entries about a user
        // who asked to be erased — is not an audit requirement here, it is a data-retention
        // decision nobody made.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
