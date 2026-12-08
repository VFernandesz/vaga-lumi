using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class JobInterestConfiguration : IEntityTypeConfiguration<JobInterest>
{
    public void Configure(EntityTypeBuilder<JobInterest> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(interest => interest.Id);

        // One row per user per job, which is also the index the store looks a row up by and the
        // one the job list joins on. Without it a second action on the same job would insert a
        // second row, and the list would have to decide which of two answers about "hidden" to
        // believe.
        builder.HasIndex(interest => new { interest.UserId, interest.JobId })
            .IsUnique();

        // The list reads "which of this user's jobs are hidden" on every page, and a followed job
        // is a short list somebody will want on its own screen. Filtered, so the index holds the
        // rows that say something rather than every row that was ever emptied.
        builder.HasIndex(interest => new { interest.UserId, interest.Hidden })
            .HasFilter("\"Hidden\"");

        builder.HasIndex(interest => new { interest.UserId, interest.Tracked })
            .HasFilter("\"Tracked\"");

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(interest => interest.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(interest => interest.Tracked).IsRequired();
        builder.Property(interest => interest.Hidden).IsRequired();
        builder.Property(interest => interest.CreatedAt).IsRequired();
        builder.Property(interest => interest.UpdatedAt).IsRequired();
    }
}
