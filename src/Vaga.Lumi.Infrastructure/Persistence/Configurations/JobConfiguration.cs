using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Skills;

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
    /// Maps the tag collections and the canonical keys derived from them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// PostgreSQL arrays rather than <c>jsonb</c>, which is a considered departure from
    /// <c>docs/PLAN.md</c>. The question these columns exist to answer is "which jobs carry skill
    /// X", and for that an array with a GIN index is the better instrument: the provider maps
    /// <c>Contains(x)</c> straight onto the <c>@&gt;</c> operator, the index is the default
    /// <c>array_ops</c>, and the column holds a list of short strings — which is what an array is
    /// for and what <c>jsonb</c> would only wrap in a document model nothing here needs.
    /// </para>
    /// <para>
    /// The GIN index is on <see cref="Job.SkillKeys"/>, and used to be on
    /// <see cref="Job.Skills"/>. That index was answering the right question against the wrong
    /// column: a filter arrives holding a canonical <c>SkillKey</c>, and the raw tags hold whatever
    /// the advertiser typed, so <c>?skill=dotnet</c> would scan the index and miss <c>.NET Core</c>.
    /// The three tag lists are kept — they are what the score reads importance from, and the
    /// provider's own words are worth keeping — but they are read as part of a job already found
    /// and never searched across, and an index nobody can query correctly is write cost with no
    /// reader.
    /// </para>
    /// <para>
    /// The keys are stored as their canonical strings through an element converter rather than as a
    /// nested object, the same choice the profile's skills make: a <c>SkillKey</c> is a value with
    /// one field, and <c>FromCanonical</c> exists so a stored key comes back as itself without
    /// being folded again.
    /// </para>
    /// </remarks>
    private static void ConfigureTags(EntityTypeBuilder<Job> builder)
    {
        builder.PrimitiveCollection(job => job.SkillKeys)
            .ElementType(element => element
                .HasConversion<SkillKeyConverter>()
                .HasMaxLength(SkillKey.MaxLength))
            .IsRequired();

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

        builder.HasIndex(job => job.SkillKeys)
            .HasMethod("gin");
    }
}

/// <summary>
/// Stores a <see cref="SkillKey"/> as its canonical string.
/// </summary>
/// <remarks>
/// A named converter type rather than the inline lambda pair used elsewhere, because an element
/// converter inside a primitive collection has to be given as a type: EF Core builds it per element
/// and has nowhere to keep a closure.
/// </remarks>
internal sealed class SkillKeyConverter : ValueConverter<SkillKey, string>
{
    public SkillKeyConverter()
        : base(key => key.Value, value => SkillKey.FromCanonical(value))
    {
    }
}
