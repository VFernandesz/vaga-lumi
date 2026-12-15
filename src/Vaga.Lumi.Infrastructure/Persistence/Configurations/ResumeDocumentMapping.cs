using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

/// <summary>
/// How a <see cref="ResumeDocument"/> is stored, for every entity that owns one.
/// </summary>
/// <remarks>
/// One mapping for the base résumé and the tailored one, so the two cannot drift: a document saved
/// as a version and the same document printed for a job are the same JSON.
/// </remarks>
internal static class ResumeDocumentMapping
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
    internal static readonly ValueConverter<YearMonth, string> MonthAsText =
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
    internal static readonly ValueConverter<SkillKey, string> KeyAsText =
        new(key => key.Value, value => SkillKey.FromCanonical(value));

    /// <summary>
    /// Declares the owned-type tree of a document under every entity that owns one, before any of
    /// them is configured.
    /// </summary>
    /// <remarks>
    /// A CLR type owned by one entity is an ordinary owned type; owned by a second, EF Core turns it
    /// into one shared-type entity per owner. If that conversion happens after the first owner was
    /// configured, the copy it makes loses the element converter on the bullets' skill list, and
    /// the model refuses to build with "<c>IReadOnlyList&lt;SkillKey&gt;</c> could not be mapped".
    /// Declaring both trees first makes every conversion happen while there is nothing yet to lose;
    /// <see cref="Configure"/> then configures each copy. A new owner of a document is added here.
    /// </remarks>
    public static void DeclareOwners(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        DeclareTree(modelBuilder.Entity<ResumeVersion>().OwnsOne(resume => resume.Document));
        DeclareTree(modelBuilder.Entity<TailoredResume>().OwnsOne(tailored => tailored.Document));
    }

    private static void DeclareTree<TOwner>(OwnedNavigationBuilder<TOwner, ResumeDocument> document)
        where TOwner : class
    {
        document.OwnsOne(content => content.Header);
        document.OwnsMany(content => content.Experience, job => job.OwnsMany(entry => entry.Bullets));
        document.OwnsMany(content => content.Education);
        document.OwnsMany(content => content.Skills);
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
    public static void Configure<TOwner>(OwnedNavigationBuilder<TOwner, ResumeDocument> document)
        where TOwner : class
    {
        ArgumentNullException.ThrowIfNull(document);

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
    }

    /// <summary><c>yyyy-MM</c>, which is always seven characters.</summary>
    private static int MonthLength => 7;
}
