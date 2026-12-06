using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(session => session.Id);

        builder.Property(session => session.Id)
            .HasMaxLength(UserSession.IdMaxLength)
            .IsRequired();

        builder.Property(session => session.UserId)
            .IsRequired();

        builder.Property(session => session.ProtectedTicket)
            .HasMaxLength(UserSession.ProtectedTicketMaxLength)
            .IsRequired();

        builder.Property(session => session.CreatedAt).IsRequired();
        builder.Property(session => session.LastSeenAt).IsRequired();
        builder.Property(session => session.ExpiresAt).IsRequired();

        // Revoking every session a user holds, and the cleanup of expired rows, are the only two
        // queries that do not go by primary key. Both get an index.
        builder.HasIndex(session => session.UserId);
        builder.HasIndex(session => session.ExpiresAt);

        // Deleting the account signs out every device it was signed in on.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
