using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Infrastructure.Persistence.Configurations;

internal sealed class ResumeVersionConfiguration : IEntityTypeConfiguration<ResumeVersion>
{
    public void Configure(EntityTypeBuilder<ResumeVersion> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.HasKey(resume => resume.Id);

        // One row per user per version number, and the index both reads use: "my newest" is a
        // backwards scan of its first entry and "my version 3" is a seek. Unique, so two saves
        // racing for the next number end with one refused by the database rather than with two
        // rows both calling themselves version 3 — which no later read could tell apart.
        // An alternate key rather than a unique index, because a tailored résumé names its base
        // as (user, version) and a foreign key needs a key to point at; the key's own unique index
        // is the index above, so there is still only one.
        builder.HasAlternateKey(resume => new { resume.UserId, resume.Version });

        builder.Property(resume => resume.Version).IsRequired();
        builder.Property(resume => resume.CreatedAt).IsRequired();

        builder.OwnsOne(resume => resume.Document, ResumeDocumentMapping.Configure);
    }
}
