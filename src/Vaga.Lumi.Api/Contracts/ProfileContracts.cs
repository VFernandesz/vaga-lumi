using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// The body of <c>PUT /me/profile</c>: the whole profile, every time.
/// </summary>
/// <remarks>
/// A whole-profile body rather than a patch, matching <see cref="ProfileDraft"/>. A partial update
/// would have to guess whether a skill that was not sent was removed or merely omitted, and the
/// screen that edits skills shows all of them at once anyway.
/// </remarks>
/// <param name="TargetSeniority">
/// The seniority being aimed at, as the name of a <see cref="JobSeniority"/> (<c>Junior</c>,
/// <c>Mid</c>, <c>Senior</c>, <c>Staff</c>, <c>Leadership</c>), or <see langword="null"/> for none.
/// </param>
/// <param name="PreferredHiringModels">
/// The contracts worth considering, as names of <see cref="JobHiringModel"/> (<c>Pj</c>, <c>Eor</c>,
/// <c>Clt</c>). Empty means no preference, which scores every contract alike — never none of them.
/// </param>
/// <param name="Skills">The claimed skills. Null and empty mean the same thing: none.</param>
public sealed record SaveProfileRequest(
    string? TargetSeniority,
    IReadOnlyList<string?>? PreferredHiringModels,
    IReadOnlyList<SaveProfileSkillRequest?>? Skills);

/// <summary>
/// One claimed skill on the way in, spelled however the person spells it.
/// </summary>
/// <param name="Name">
/// The skill as typed. Normalised server-side, so <c>postgres</c> and <c>PostgreSQL</c> arrive as
/// the same skill — and are refused as a pair, because each carries its own weight.
/// </param>
/// <param name="Weight">
/// How much it counts, from <see cref="ProfileSkill.MinWeight"/> to
/// <see cref="ProfileSkill.MaxWeight"/>.
/// </param>
/// <param name="Years">Years of experience, or <see langword="null"/> when not stated.</param>
public sealed record SaveProfileSkillRequest(string? Name, int Weight, int? Years);

/// <summary>
/// What both <c>GET</c> and <c>PUT /me/profile</c> return.
/// </summary>
/// <remarks>
/// <para>
/// The same shape for a user who has never saved anything: <see cref="Empty"/>, with a null
/// <see cref="UpdatedAt"/>. A 404 would be defensible — there is no row — and it would make every
/// screen handle two shapes for one meaning, "nothing filled in yet".
/// </para>
/// <para>
/// <c>PUT</c> answers with the stored profile rather than 204 on purpose: the server canonicalises
/// what was sent, so the response is where the caller learns that <c>postgres</c> is now
/// <c>PostgreSQL</c>. A 204 would leave the screen displaying text the server has already
/// rewritten.
/// </para>
/// </remarks>
public sealed record ProfileResponse(
    string? TargetSeniority,
    IReadOnlyList<string> PreferredHiringModels,
    IReadOnlyList<ProfileSkillResponse> Skills,
    DateTimeOffset? UpdatedAt)
{
    /// <summary>A profile nobody has filled in yet.</summary>
    public static ProfileResponse Empty { get; } = new(null, [], [], null);
}

/// <summary>
/// One claimed skill on the way out.
/// </summary>
/// <param name="Key">
/// The canonical skill. Stable, and the value a later phase puts in a filter URL
/// (<c>?skill=dotnet</c>) — which is why it travels even though a screen shows
/// <paramref name="Name"/>.
/// </param>
/// <param name="Name">
/// What to show: the curated spelling when the vocabulary knows the skill, otherwise the text as it
/// was typed.
/// </param>
/// <param name="Weight">How much it counts.</param>
/// <param name="Years">Years of experience, when stated.</param>
public sealed record ProfileSkillResponse(string Key, string Name, int Weight, int? Years);

/// <summary>
/// Reads the enumerations this contract spells as names.
/// </summary>
/// <remarks>
/// Shared by the validator and the endpoint so the two cannot disagree about what parses: the
/// validator turns a bad name into a 400, and the endpoint then maps the same value without
/// re-checking it.
/// <para>
/// <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> alone is not enough — it accepts any
/// number, so <c>"99"</c> would parse into an undefined <see cref="JobSeniority"/> and reach the
/// domain. Hence the <see cref="Enum.IsDefined{TEnum}(TEnum)"/> beside every parse.
/// </para>
/// </remarks>
internal static class ProfileWire
{
    public static bool TryReadSeniority(string? value, out JobSeniority seniority) =>
        Enum.TryParse(value, ignoreCase: true, out seniority) && Enum.IsDefined(seniority);

    public static bool TryReadHiringModel(string? value, out JobHiringModel model) =>
        Enum.TryParse(value, ignoreCase: true, out model) && Enum.IsDefined(model);
}
