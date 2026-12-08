using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Skills;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class ProfileConfiguration : IEntityTypeConfiguration<Profile>
{
    public void Configure(EntityTypeBuilder<Profile> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(profile => profile.Id);

        // One profile per user, enforced by the database and not only by the store's query. Two
        // rows would make SingleOrDefaultAsync throw for that user on every read, with no way back
        // through the application.
        builder.HasIndex(profile => profile.UserId)
            .IsUnique();

        // Enums as text, like everywhere else here: a row read months later should say "Mid", not
        // "2", and renumbering an enum must not silently reinterpret existing rows.
        builder.Property(profile => profile.TargetSeniority)
            .HasConversion<string>()
            .HasMaxLength(32);

        builder.PrimitiveCollection(profile => profile.PreferredHiringModels)
            .ElementType(element => element.HasConversion<string>().HasMaxLength(32))
            .IsRequired();

        builder.Property(profile => profile.CreatedAt).IsRequired();
        builder.Property(profile => profile.UpdatedAt).IsRequired();

        ConfigureSkills(builder);
    }

    /// <summary>
    /// Maps the weighted skills into one <c>jsonb</c> column.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A JSON column rather than a child table, which is the opposite of the choice made for
    /// <c>Job.Skills</c> and for the same reason: the shape should follow the question. A job's
    /// skills are searched across every job, so they are an array with a GIN index. A profile's
    /// skills are only ever read as part of the profile that owns them — this instance has one
    /// profile per user and no query that asks which users hold a skill — so a separate table would
    /// add a join and a second write path to buy an index nobody reads.
    /// </para>
    /// <para>
    /// The key is stored as its canonical string through a converter, rather than as a nested
    /// object. <see cref="SkillKey"/> is a value with one field; writing it as <c>{"value": "..."}</c>
    /// would put a wrapper in every row for no reader's benefit, and
    /// <see cref="SkillKey.FromCanonical"/> exists precisely so a stored key comes back as itself
    /// without being folded again.
    /// </para>
    /// </remarks>
    private static void ConfigureSkills(EntityTypeBuilder<Profile> builder) =>
        builder.OwnsMany(profile => profile.Skills, skills =>
        {
            skills.ToJson();

            skills.Property(skill => skill.Key)
                .HasConversion(key => key.Value, value => SkillKey.FromCanonical(value))
                .HasMaxLength(SkillKey.MaxLength)
                .IsRequired();

            skills.Property(skill => skill.DisplayName)
                .HasMaxLength(ProfileSkill.DisplayNameMaxLength)
                .IsRequired();

            skills.Property(skill => skill.Weight).IsRequired();
            skills.Property(skill => skill.Years);
        });
}
