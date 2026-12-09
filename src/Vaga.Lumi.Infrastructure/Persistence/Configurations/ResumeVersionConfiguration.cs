using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class ResumeVersionConfiguration : IEntityTypeConfiguration<ResumeVersion>
{
    /// <summary>
    /// Stores a month as its <c>yyyy-MM</c> text.
    /// </summary>
    /// <remarks>
    /// Text rather than two integers or a date. Two integers would be two fields to keep in step;
    /// a date would need a day, which is the one thing <see cref="YearMonth"/> exists not to
    /// invent. <c>yyyy-MM</c> sorts lexicographically in the order months actually run, so even a
    /// hand-written query over the JSON compares correctly.
    /// </remarks>
    private static readonly ValueConverter<YearMonth, string> MonthAsText =
        new(month => month.ToString(), text => YearMonth.Parse(text));

    /// <summary>
    /// Stores a skill key as its canonical string.
    /// </summary>
    /// <remarks>
    /// Not a nested object. A <see cref="SkillKey"/> is a value with one field; writing it as
    /// <c>{"value": "..."}</c> would put a wrapper in every row for no reader's benefit, and
    /// <see cref="SkillKey.FromCanonical"/> exists precisely so a stored key comes back as itself
    /// without being folded through the vocabulary again.
    /// </remarks>
    private static readonly ValueConverter<SkillKey, string> KeyAsText =
        new(key => key.Value, value => SkillKey.FromCanonical(value));

    public void Configure(EntityTypeBuilder<ResumeVersion> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(resume => resume.Id);

        // One row per user per version number, and the index both reads use: "my newest" is a
        // backwards scan of its first entry and "my version 3" is a seek. Unique, so two saves
        // racing for the next number end with one refused by the database rather than with two
        // rows both calling themselves version 3 — which no later read could tell apart.
        builder.HasIndex(resume => new { resume.UserId, resume.Version })
            .IsUnique();

        builder.Property(resume => resume.Version).IsRequired();
        builder.Property(resume => resume.CreatedAt).IsRequired();

        ConfigureDocument(builder);
    }

    /// <summary>
    /// Maps the whole document into one <c>jsonb</c> column.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same choice <c>Profile.Skills</c> makes, and for the same reason: the shape follows the
    /// question. A résumé is only ever read whole — to draw it, to print it, to hand the relevant
    /// parts of it to a model — and no query here asks which users have worked at a given company.
    /// Child tables would mean five of them, five cascades and a join per section, bought to serve
    /// an index nobody reads.
    /// </para>
    /// <para>
    /// It also fits what a version <em>is</em>. A row is frozen, so there is nothing to update in
    /// place and no concurrent write to a nested row to worry about: the document goes in as one
    /// value and comes back as one value. A new section later is then a new field in the JSON
    /// rather than a table and a migration — an older document simply reads back without it.
    /// </para>
    /// <para>
    /// The lengths are declared even though <c>jsonb</c> does not enforce them. They match the
    /// domain's own constants, which is where the enforcement is, and the day a section moves to a
    /// column they are already right.
    /// </para>
    /// </remarks>
    private static void ConfigureDocument(EntityTypeBuilder<ResumeVersion> builder) =>
        builder.OwnsOne(resume => resume.Document, document =>
        {
            document.ToJson();

            document.Property(content => content.Summary)
                .HasMaxLength(ResumeDocument.SummaryMaxLength);

            document.OwnsOne(content => content.Header, header =>
            {
                header.Property(who => who.FullName)
                    .HasMaxLength(ResumeHeader.FullNameMaxLength)
                    .IsRequired();

                header.Property(who => who.Headline).HasMaxLength(ResumeHeader.HeadlineMaxLength);
                header.Property(who => who.Location).HasMaxLength(ResumeHeader.LocationMaxLength);
                header.Property(who => who.Email).HasMaxLength(ResumeHeader.EmailMaxLength);
                header.Property(who => who.Phone).HasMaxLength(ResumeHeader.PhoneMaxLength);
            });

            document.OwnsMany(content => content.Experience, job =>
            {
                job.Property(entry => entry.Company)
                    .HasMaxLength(ResumeExperience.CompanyMaxLength)
                    .IsRequired();

                job.Property(entry => entry.Role)
                    .HasMaxLength(ResumeExperience.RoleMaxLength)
                    .IsRequired();

                job.Property(entry => entry.Start)
                    .HasConversion(MonthAsText)
                    .HasMaxLength(MonthLength)
                    .IsRequired();

                job.Property(entry => entry.End)
                    .HasConversion(MonthAsText)
                    .HasMaxLength(MonthLength);

                job.OwnsMany(entry => entry.Bullets, bullet =>
                {
                    bullet.Property(line => line.Text)
                        .HasMaxLength(ResumeBullet.TextMaxLength)
                        .IsRequired();

                    bullet.PrimitiveCollection(line => line.Skills)
                        .ElementType(element => element
                            .HasConversion(KeyAsText)
                            .HasMaxLength(SkillKey.MaxLength))
                        .IsRequired();
                });
            });

            document.OwnsMany(content => content.Education, course =>
            {
                course.Property(entry => entry.Institution)
                    .HasMaxLength(ResumeEducation.InstitutionMaxLength)
                    .IsRequired();

                course.Property(entry => entry.Course)
                    .HasMaxLength(ResumeEducation.CourseMaxLength)
                    .IsRequired();

                course.Property(entry => entry.Start)
                    .HasConversion(MonthAsText)
                    .HasMaxLength(MonthLength)
                    .IsRequired();

                course.Property(entry => entry.End)
                    .HasConversion(MonthAsText)
                    .HasMaxLength(MonthLength);
            });

            document.OwnsMany(content => content.Skills, skill =>
            {
                skill.Property(entry => entry.Key)
                    .HasConversion(KeyAsText)
                    .HasMaxLength(SkillKey.MaxLength)
                    .IsRequired();

                skill.Property(entry => entry.DisplayName)
                    .HasMaxLength(ResumeSkill.DisplayNameMaxLength)
                    .IsRequired();
            });
        });

    /// <summary><c>yyyy-MM</c>, which is always seven characters.</summary>
    private static int MonthLength => 7;
}
