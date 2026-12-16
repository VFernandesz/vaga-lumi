using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class TailoredResumeConfiguration : IEntityTypeConfiguration<TailoredResume>
{
    public void Configure(EntityTypeBuilder<TailoredResume> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(tailored => tailored.Id);

        builder.OwnsOne(tailored => tailored.Document, ResumeDocumentMapping.Configure);

        // The job page lists one person's generations for one job, newest first, and a request
        // looks there for one still pending before queueing another.
        builder.HasIndex(tailored => new { tailored.UserId, tailored.JobId, tailored.RequestedAt });

        // The daily limit counts one person's requests over the last day.
        builder.HasIndex(tailored => new { tailored.UserId, tailored.RequestedAt });

        // The worker's only question is "what is still pending, oldest first", across everyone.
        // Partial, so the index stays the size of the backlog rather than of the history.
        builder.HasIndex(tailored => tailored.RequestedAt)
            .HasDatabaseName("IX_TailoredResumes_Pending")
            .HasFilter("\"Status\" = 'Pending'");

        // Restrict, not cascade: a tailored résumé is a record of what was sent, and removing a
        // job or a base version must not quietly take that record with it. The catalogue never
        // deletes a job; a pruning of old versions, if one is ever written, has to see the rows
        // that still name a version and decide about them first (docs/adr/0024).
        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(tailored => tailored.JobId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ResumeVersion>()
            .WithMany()
            .HasForeignKey(tailored => new { tailored.UserId, tailored.BaseVersion })
            .HasPrincipalKey(resume => new { resume.UserId, resume.Version })
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(tailored => tailored.BaseVersion).IsRequired();

        builder.Property(tailored => tailored.Method)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(tailored => tailored.Status)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(tailored => tailored.Failure)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(tailored => tailored.RequestedAt).IsRequired();

        builder.Property(tailored => tailored.FileKey)
            .HasMaxLength(TailoredResume.FileKeyMaxLength);

        builder.Property(tailored => tailored.Model)
            .HasMaxLength(TailoredResume.ModelMaxLength);

        builder.Property(tailored => tailored.ManualAnswer)
            .HasMaxLength(TailoredResume.ManualAnswerMaxLength);

        builder.Property(tailored => tailored.ManualFingerprint)
            .HasMaxLength(TailoredResume.FingerprintLength);

        builder.PrimitiveCollection(tailored => tailored.Matched)
            .ElementType(element => element
                .HasConversion<SkillKeyConverter>()
                .HasMaxLength(SkillKey.MaxLength))
            .IsRequired();
    }
}
