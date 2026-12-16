using System.Security.Cryptography;
using System.Text;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// The prompt a person pastes into their own assistant, and the fingerprint that ties an answer to it.
/// </summary>
public sealed class ManualPromptTests
{
    private const string Title = "Desenvolvedora Backend";
    private const string Advert = "Procuramos alguém para APIs em C#.";

    private static readonly IReadOnlyList<SkillKey> Skills = [SkillKey.From("C#"), SkillKey.From("PostgreSQL")];

    private static readonly IReadOnlyList<SentBullet> Lines =
        [new SentBullet("b1", ResumeBullet.Create("Criei a API de pedidos", ["C#"]))];

    [Fact]
    public void For_Joins_SystemAndUser_WithABlankLine()
    {
        var chat = TailoringPrompt.Build(Title, Skills, Advert, Lines);

        Assert.Equal(chat.System + "\n\n" + chat.User, ManualPrompt.For(Title, Skills, Advert, Lines).Text);
    }

    [Fact]
    public void For_Fingerprint_IsSixteenLowercaseHex_OfTheText()
    {
        var prompt = ManualPrompt.For(Title, Skills, Advert, Lines);
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompt.Text)))[..16];

        Assert.Matches("^[0-9a-f]{16}$", prompt.Fingerprint);
        Assert.Equal(expected, prompt.Fingerprint);
    }

    [Fact]
    public void For_IsDeterministic() =>
        Assert.Equal(ManualPrompt.For(Title, Skills, Advert, Lines), ManualPrompt.For(Title, Skills, Advert, Lines));

    [Fact]
    public void For_Fingerprint_Changes_WhenASkillChanges() =>
        Assert.NotEqual(
            ManualPrompt.For(Title, Skills, Advert, Lines).Fingerprint,
            ManualPrompt.For(Title, [SkillKey.From("C#")], Advert, Lines).Fingerprint);

    [Fact]
    public void For_Fingerprint_Changes_WhenALineChanges() =>
        Assert.NotEqual(
            ManualPrompt.For(Title, Skills, Advert, Lines).Fingerprint,
            ManualPrompt.For(Title, Skills, Advert, [new SentBullet("b1", ResumeBullet.Create("Criei a API de vendas", ["C#"]))]).Fingerprint);

    [Fact]
    public void Matches_Compares_TheFingerprint()
    {
        var prompt = ManualPrompt.For(Title, Skills, Advert, Lines);

        Assert.True(ManualPrompt.Matches(prompt.Fingerprint, prompt));
        Assert.False(ManualPrompt.Matches("0000000000000000", prompt));
    }
}
