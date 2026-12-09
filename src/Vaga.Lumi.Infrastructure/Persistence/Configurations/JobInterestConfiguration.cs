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

        // The board reads this one: every job of mine that is in the pipeline, which is a short
        // list beside a catalogue of thousands. Filtered to the rows that are in it, so the index
        // is the size of the board rather than of every job anybody ever touched, and ordered by
        // stage because the board is read a column at a time.
        builder.HasIndex(interest => new { interest.UserId, interest.Stage })
            .HasFilter("\"Stage\" IS NOT NULL");

        // The outbox. Filtered to the rows with something scheduled, which is almost never more
        // than a handful, so the worker's "is there anything to do" runs against an index the size
        // of the backlog rather than the size of everything anybody ever hid. The order of the
        // columns follows the two questions asked of it: whose work is waiting, and which of one
        // person's is due.
        builder.HasIndex(interest => new { interest.UserId, interest.DeliveryDueAt })
            .HasFilter("\"DeliveryDueAt\" IS NOT NULL");

        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(interest => interest.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(interest => interest.Hidden).IsRequired();

        // Nullable, and that is the model: no stage means not in the pipeline, which is the
        // provider's own shape. Text for the reason the failure enum below is.
        builder.Property(interest => interest.Stage)
            .HasConversion<string>()
            .HasMaxLength(16);

        builder.Property(interest => interest.Outcome)
            .HasConversion<string>()
            .HasMaxLength(16);

        // What the provider was last told, in the same text form and with the same lengths as the
        // decided values above. Nullable for the same reason they are: no stage is "not in the
        // provider's list", which is a value and not a gap.
        builder.Property(interest => interest.StageDelivered)
            .HasConversion<string>()
            .HasMaxLength(16);

        builder.Property(interest => interest.OutcomeDelivered)
            .HasConversion<string>()
            .HasMaxLength(16);

        builder.Property(interest => interest.HiddenDelivered).IsRequired();
        builder.Property(interest => interest.DeliveryAttempts).IsRequired();

        // Text, like every other enum here: a row inspected while something is going wrong should
        // say "TokenRejected", and renumbering the enum must not change what old rows mean.
        builder.Property(interest => interest.DeliveryFailure)
            .HasConversion<string>()
            .HasMaxLength(32);
        builder.Property(interest => interest.CreatedAt).IsRequired();
        builder.Property(interest => interest.UpdatedAt).IsRequired();
    }
}
