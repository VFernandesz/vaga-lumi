using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class JobMatchConfiguration : IEntityTypeConfiguration<JobMatch>
{
    public void Configure(EntityTypeBuilder<JobMatch> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(match => match.Id);

        // One score per user per job. The store looks a match up by job and would otherwise insert
        // a second row for a batch that overlapped a previous one, leaving two scores where a
        // screen reads one and cannot say which.
        builder.HasIndex(match => new { match.UserId, match.JobId })
            .IsUnique();

        // The index the job list is for: one user's scores, best first. Descending on the value so
        // the ordering the screen asks for is a forward scan rather than a sort.
        builder.HasIndex(match => new { match.UserId, match.Value })
            .IsDescending(false, true);

        // A match points at a shared catalogue row. Nothing deletes a job — a closed one is kept
        // because somebody may have applied to it — but if anything ever did, a score for a job
        // that no longer exists is not a row worth keeping.
        builder.HasOne<Job>()
            .WithMany()
            .HasForeignKey(match => match.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(match => match.Value).IsRequired();
        builder.Property(match => match.SkillsScore).IsRequired();
        builder.Property(match => match.SeniorityAdjustment).IsRequired();
        builder.Property(match => match.HiringModelAdjustment).IsRequired();
        builder.Property(match => match.SkillsUnknown).IsRequired();
        builder.Property(match => match.AlgorithmVersion).IsRequired();
        builder.Property(match => match.ComputedAt).IsRequired();

        ConfigureSkills(builder);
    }

    /// <summary>
    /// Maps the explanation into two <c>jsonb</c> columns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same choice as the profile's skills and for the same reason: these lists are only ever
    /// read as part of the score that owns them. Nothing asks which users are missing Kubernetes —
    /// and when something does, the question belongs to the job's own skill array, which is
    /// indexed for it.
    /// </para>
    /// <para>
    /// Stored at all, rather than recomputed for display, because the explanation has to agree with
    /// the number beside it. Recomputing it at render time against a profile edited since would
    /// show a reason that does not add up to the score it explains.
    /// </para>
    /// </remarks>
    private static void ConfigureSkills(EntityTypeBuilder<JobMatch> builder)
    {
        Configure(builder.OwnsMany(match => match.Matched));
        Configure(builder.OwnsMany(match => match.Missing));

        static void Configure(OwnedNavigationBuilder<JobMatch, ScoredSkill> skills)
        {
            skills.ToJson();

            // The canonical key as its string, not as a nested object: see the remarks on the
            // profile's own skills. FromCanonical is what reads one back without folding it again.
            skills.Property(skill => skill.Key)
                .HasConversion(key => key.Value, value => SkillKey.FromCanonical(value))
                .HasMaxLength(SkillKey.MaxLength)
                .IsRequired();

            skills.Property(skill => skill.Name)
                .HasMaxLength(Job.SkillMaxLength)
                .IsRequired();

            // As text, like every other enum here: a row read months later should say "Core", and
            // renumbering must not silently reinterpret what is already stored.
            skills.Property(skill => skill.Importance)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
        }
    }
}
