using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(job => job.Id);

        builder.Property(job => job.Slug)
            .HasMaxLength(Job.SlugMaxLength)
            .IsRequired();

        // The natural key. Unique in the database and not merely in the sync's logic: the upsert
        // matches on it, and a duplicate row would make the same job appear twice and be updated
        // half the time.
        builder.HasIndex(job => job.Slug)
            .IsUnique();

        builder.Property(job => job.Title)
            .HasMaxLength(Job.TitleMaxLength)
            .IsRequired();

        builder.Property(job => job.CompanyName)
            .HasMaxLength(Job.CompanyNameMaxLength);

        builder.Property(job => job.CompanySlug)
            .HasMaxLength(Job.CompanySlugMaxLength);

        builder.Property(job => job.Location)
            .HasMaxLength(Job.LocationMaxLength);

        // Enums as text, like everywhere else here: a row read months later should say "Closed",
        // not "2", and renumbering an enum must not silently reinterpret existing rows.
        builder.Property(job => job.HiringInBrazil)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(job => job.WorkMode)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(job => job.Seniority)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.Property(job => job.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(job => job.DescriptionMarkdown)
            .HasMaxLength(Job.DescriptionMaxLength);

        builder.Property(job => job.SourceUrl)
            .HasMaxLength(Job.UrlMaxLength);

        builder.Property(job => job.ApplyUrl)
            .HasMaxLength(Job.UrlMaxLength);

        builder.Property(job => job.FirstSeenAt).IsRequired();
        builder.Property(job => job.LastSeenAt).IsRequired();

        ConfigureTags(builder);

        // The access pattern of the sync's closing step and of the job list alike: open jobs,
        // ordered or filtered by when they were last seen.
        builder.HasIndex(job => new { job.Status, job.LastSeenAt })
            .IsDescending(false, true);
    }

    /// <summary>
    /// Maps the four tag collections.
    /// </summary>
    /// <remarks>
    /// <para>
    /// PostgreSQL arrays rather than <c>jsonb</c>, which is a considered departure from
    /// <c>docs/PLAN.md</c>. The question these columns exist to answer is "which jobs carry skill
    /// X", and for that an array with a GIN index is the better instrument: the provider maps
    /// <c>Skills.Contains(x)</c> straight onto the <c>@&gt;</c> operator, the index is the default
    /// <c>array_ops</c>, and the column holds a list of short strings — which is what an array is
    /// for and what <c>jsonb</c> would only wrap in a document model nothing here needs.
    /// </para>
    /// <para>
    /// The GIN index is on <see cref="Job.Skills"/> alone. The other three lists are read as part of
    /// a job that has already been found, never searched across, and an index nobody queries is
    /// write cost with no reader.
    /// </para>
    /// </remarks>
    private static void ConfigureTags(EntityTypeBuilder<Job> builder)
    {
        builder.PrimitiveCollection(job => job.Skills)
            .ElementType(element => element.HasMaxLength(Job.SkillMaxLength))
            .IsRequired();

        builder.PrimitiveCollection(job => job.CoreSkills)
            .ElementType(element => element.HasMaxLength(Job.SkillMaxLength))
            .IsRequired();

        builder.PrimitiveCollection(job => job.BonusSkills)
            .ElementType(element => element.HasMaxLength(Job.SkillMaxLength))
            .IsRequired();

        // Text, for the same reason as the scalar enums above.
        builder.PrimitiveCollection(job => job.HiringModels)
            .ElementType(element => element.HasConversion<string>().HasMaxLength(32))
            .IsRequired();

        builder.HasIndex(job => job.Skills)
            .HasMethod("gin");
    }
}
