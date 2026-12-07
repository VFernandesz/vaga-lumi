using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class SyncRunConfiguration : IEntityTypeConfiguration<SyncRun>
{
    public void Configure(EntityTypeBuilder<SyncRun> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(run => run.Id);

        builder.Property(run => run.StartedAt).IsRequired();

        builder.Property(run => run.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(run => run.Error)
            .HasMaxLength(SyncRun.ErrorMaxLength);

        // Newest first, which is the only way this table is ever read: "what did the last round
        // do, and did it finish".
        builder.HasIndex(run => run.StartedAt)
            .IsDescending();
    }
}
