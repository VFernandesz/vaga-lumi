using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// What a model's rewording may and may not do to a line before it is printed.
/// </summary>
public sealed class BulletRewriteCheckTests
{
    private const string Original = "Criei a API de pedidos em .NET com 3 serviços";

    private static readonly IReadOnlyList<SkillKey> JobSkills =
        [SkillKey.From("dotnet"), SkillKey.From("postgresql")];

    private static readonly IReadOnlyList<SentBullet> Sent =
        [new("b1", ResumeBullet.Create(Original, ["dotnet"]))];

    [Fact]
    public void MissingId_IsInvalid()
    {
        var result = BulletRewriteCheck.Check(Sent, [], JobSkills);

        Assert.False(result.IsValid);
        Assert.Empty(result.TextById);
    }

    [Fact]
    public void DuplicateId_IsInvalid()
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", Original), new("b1", Original)], JobSkills);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void UnknownId_IsInvalid()
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", Original), new("b2", "outra")], JobSkills);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void GoodRewrite_IsKept()
    {
        const string reworded = "Desenvolvi a API de pedidos em .NET com 3 serviços";

        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.True(result.IsValid);
        Assert.Equal(reworded, result.TextById["b1"]);
        Assert.Equal(1, result.Rewritten);
        Assert.Equal(0, result.KeptOriginal);
    }

    [Fact]
    public void SameText_CountsAsKeptOriginal()
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", Original)], JobSkills);

        Assert.Equal(Original, result.TextById["b1"]);
        Assert.Equal(0, result.Rewritten);
        Assert.Equal(1, result.KeptOriginal);
    }

    [Theory]
    [InlineData("Desenvolvi a API de pedidos em .NET com 5 serviços")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços, reduzindo a latência em 40%")]
    [InlineData("Desenvolvi a API de pedidos em .NET e PostgreSQL com 3 serviços")]
    [InlineData("Desenvolvi a API de pedidos em .NET com React e 3 serviços")]
    [InlineData("   ")]
    [InlineData("Desenvolvi a API\nde pedidos em .NET com 3 serviços")]
    public void Unacceptable_Line_KeepsOriginal(string reworded)
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.True(result.IsValid);
        Assert.Equal(Original, result.TextById["b1"]);
        Assert.Equal(0, result.Rewritten);
        Assert.Equal(1, result.KeptOriginal);
    }

    [Theory]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços e cinco engenheiros")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços para milhares de usuários")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços, dobrando as vendas")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços, cortando a latência pela metade")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços e dezenas de clientes")]
    [InlineData("Desenvolvi a API de pedidos em .NET com 3 serviços e quarenta por cento menos erros")]
    [InlineData("Built the orders API in .NET with 3 services for thousands of users")]
    [InlineData("Built the orders API in .NET with 3 services, twice as fast")]
    [InlineData("Built the orders API in .NET with 3 services and a million requests")]
    public void NumberWritten_AsAWord_KeepsOriginal(string reworded)
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(Original, result.TextById["b1"]);
    }

    [Fact]
    public void NumberWord_FromTheOriginal_IsAllowed()
    {
        const string original = "Liderei uma equipe de cinco pessoas em .NET";
        const string reworded = "Conduzi uma equipe de cinco pessoas em .NET";
        IReadOnlyList<SentBullet> sent = [new("b1", ResumeBullet.Create(original, ["dotnet"]))];

        var result = BulletRewriteCheck.Check(sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(reworded, result.TextById["b1"]);
    }

    [Theory]
    [InlineData("Desenvolvi uma API de pedidos em .NET com 3 serviços")]
    [InlineData("Built one orders API in .NET with 3 services")]
    public void Article_ThatIsAlsoANumber_IsAllowed(string reworded)
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(reworded, result.TextById["b1"]);
    }

    [Fact]
    public void Over400_KeepsOriginal()
    {
        var reworded = "Desenvolvi a API de pedidos em .NET com 3 serviços " + new string('x', ResumeBullet.TextMaxLength);

        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(Original, result.TextById["b1"]);
    }

    [Fact]
    public void AliasOfOwnSkill_IsAllowed()
    {
        const string reworded = "Desenvolvi a API de pedidos em dotnet core com 3 serviços";

        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(reworded, result.TextById["b1"]);
    }

    [Fact]
    public void SkillWordInsideAnotherWord_IsNotAMatch()
    {
        const string reworded = "Reactivei a API de pedidos em .NET com 3 serviços";

        var result = BulletRewriteCheck.Check(Sent, [new("b1", reworded)], JobSkills);

        Assert.Equal(reworded, result.TextById["b1"]);
    }

    [Fact]
    public void Text_IsTrimmed()
    {
        var result = BulletRewriteCheck.Check(Sent, [new("b1", "  Desenvolvi a API em .NET com 3 serviços  ")], JobSkills);

        Assert.Equal("Desenvolvi a API em .NET com 3 serviços", result.TextById["b1"]);
    }
}
