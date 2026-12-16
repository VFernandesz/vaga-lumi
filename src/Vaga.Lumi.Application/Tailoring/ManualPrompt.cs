using System.Security.Cryptography;
using System.Text;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Application.Tailoring;

/// <summary>
/// The prompt a person pastes into their own assistant, with the fingerprint that ties an answer
/// back to it.
/// </summary>
/// <remarks>
/// The same content the model mode sends (<see cref="TailoringPrompt"/>), as one block, since a
/// chat takes a single message. The fingerprint is a hash of that text, so it changes whenever
/// anything the answer depends on changes — a line, a skill, the title, the advert — and stays the
/// same while nothing does, which is what lets the server rebuild the prompt instead of storing it.
/// </remarks>
/// <param name="Text">What the person copies.</param>
/// <param name="Fingerprint">The first 16 lowercase hexadecimal characters of the text's SHA-256.</param>
public sealed record ManualPrompt(string Text, string Fingerprint)
{
    public static ManualPrompt For(
        string jobTitle,
        IReadOnlyList<SkillKey> jobSkills,
        string? advertText,
        IReadOnlyList<SentBullet> bullets)
    {
        var chat = TailoringPrompt.Build(jobTitle, jobSkills, advertText, bullets);
        var text = chat.System + "\n\n" + chat.User;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        return new ManualPrompt(text, hash[..TailoredResume.FingerprintLength]);
    }

    /// <summary>Whether an answer sent with <paramref name="fingerprint"/> replies to <paramref name="prompt"/>.</summary>
    public static bool Matches(string fingerprint, ManualPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(prompt);

        return string.Equals(fingerprint, prompt.Fingerprint, StringComparison.Ordinal);
    }
}
