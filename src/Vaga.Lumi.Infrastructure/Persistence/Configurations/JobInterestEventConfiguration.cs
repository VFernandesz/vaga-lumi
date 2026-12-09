using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class JobInterestEventConfiguration : IEntityTypeConfiguration<JobInterestEvent>
{
    public void Configure(EntityTypeBuilder<JobInterestEvent> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(row => row.Id);

        // The one question asked of this table: the history of one process, newest first. Both
        // sort keys are in the index, so reading a job page is a range scan and the twenty rows
        // come back in order rather than being sorted after the fact.
        builder.HasIndex(row => new { row.JobInterestId, row.OccurredAt, row.Id })
            .IsDescending(false, true, true);

        // The owner's own, for the questions that start with the history rather than with a job:
        // "every interview I have had", which phase 4's later half reads to explain a pipeline.
        builder.HasIndex(row => new { row.UserId, row.OccurredAt })
            .IsDescending(false, true);

        // Cascade, because a history row without its process is unreadable: it names no job, and
        // the job it is about is only reachable through the interest. The interest itself already
        // cascades from the job for the same reason.
        builder.HasOne<JobInterest>()
            .WithMany()
            .HasForeignKey(row => row.JobInterestId)
            .OnDelete(DeleteBehavior.Cascade);

        // Text, like every other enum here: a row read months later should say "Interview" rather
        // than "3", and renumbering must not rewrite what old rows mean.
        builder.Property(row => row.Kind)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(row => row.FromStage)
            .HasConversion<string>()
            .HasMaxLength(16);

        builder.Property(row => row.ToStage)
            .HasConversion<string>()
            .HasMaxLength(16);

        builder.Property(row => row.Outcome)
            .HasConversion<string>()
            .HasMaxLength(16);

        // The limit the domain enforces, declared here too so the database refuses what a bug
        // above it would otherwise store: a column with no length is a column somebody will one
        // day paste a book into.
        builder.Property(row => row.Note)
            .HasMaxLength(JobInterestEvent.NoteMaxLength);

        builder.Property(row => row.OccurredAt).IsRequired();
        builder.Property(row => row.RecordedAt).IsRequired();
    }
}
