namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// Who the résumé is about, and how to reach them.
/// </summary>
/// <remarks>
/// <para>
/// Only the name is required. Everything else is optional because a résumé without a phone number
/// is a choice a lot of people make on purpose, and a required field would have them type something
/// false into it.
/// </para>
/// <para>
/// The e-mail is not validated beyond its length, and that is deliberate. The address here is the
/// one somebody wants printed on a document — it is not used to sign in, to send anything, or to
/// identify an account, and a regular expression that refuses a valid-but-unusual address would be
/// refusing a true résumé to enforce nothing. The account's own verified e-mail, which <em>is</em>
/// load-bearing, lives on <c>User</c> and is validated where it is used.
/// </para>
/// <para>
/// No links in this version. The plan's own list stops at the core sections, and a link is the one
/// field here that would need thought rather than a length bound — what scheme to allow, whether
/// anything ever fetches it (security rule 8 says nothing does). It gets that thought in its own
/// change.
/// </para>
/// </remarks>
public sealed record ResumeHeader
{
    public const int FullNameMaxLength = 120;

    /// <summary>One line under the name: "Backend developer, .NET and PostgreSQL".</summary>
    public const int HeadlineMaxLength = 160;

    public const int LocationMaxLength = 120;

    /// <summary>The longest address the standards allow, so the bound refuses nothing real.</summary>
    public const int EmailMaxLength = 254;

    public const int PhoneMaxLength = 40;

    private ResumeHeader(
        string fullName,
        string? headline,
        string? location,
        string? email,
        string? phone)
    {
        FullName = fullName;
        Headline = headline;
        Location = location;
        Email = email;
        Phone = phone;
    }

    public string FullName { get; init; }

    public string? Headline { get; init; }

    public string? Location { get; init; }

    public string? Email { get; init; }

    public string? Phone { get; init; }

    /// <summary>
    /// Reads the header. Only the name is required.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When the name is missing, or any field is over its bound.
    /// </exception>
    public static ResumeHeader Create(
        string fullName,
        string? headline = null,
        string? location = null,
        string? email = null,
        string? phone = null) =>
        new(
            ResumeText.Required(fullName, FullNameMaxLength, nameof(fullName), "A name"),
            ResumeText.Optional(headline, HeadlineMaxLength, nameof(headline), "A headline"),
            ResumeText.Optional(location, LocationMaxLength, nameof(location), "A location"),
            ResumeText.Optional(email, EmailMaxLength, nameof(email), "An e-mail"),
            ResumeText.Optional(phone, PhoneMaxLength, nameof(phone), "A phone number"));

    public override string ToString() => FullName;
}
