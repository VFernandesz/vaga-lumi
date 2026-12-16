using System.Text.Json;
using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// Reading a model's answer strictly: the shape asked for, or nothing.
/// </summary>
public sealed class RewriteAnswerTests
{
    [Fact]
    public void Valid_Parses()
    {
        var lines = RewriteAnswer.Parse("""{"bullets":[{"id":"b1","text":"um"},{"id":"b2","text":"dois"}]}""");

        Assert.NotNull(lines);
        Assert.Equal(["b1", "b2"], lines.Select(line => line.Id));
        Assert.Equal(["um", "dois"], lines.Select(line => line.Text));
    }

    [Theory]
    [InlineData("""{"bullets":[],"note":"oi"}""")]
    [InlineData("""{"bullets":[{"id":"b1","text":"um","skills":["x"]}]}""")]
    [InlineData("""{"bullets":[{"id":"b1","text":3}]}""")]
    [InlineData("""{"bullets":[{"id":"b1"}]}""")]
    [InlineData("""{"bullets":{"id":"b1","text":"um"}}""")]
    [InlineData("""[{"id":"b1","text":"um"}]""")]
    [InlineData("""{"bullets":["um"]}""")]
    [InlineData("não é JSON")]
    [InlineData("```json\n{\"bullets\":[]}\n```")]
    [InlineData("")]
    public void Anything_ElseThanTheSchema_IsNull(string answer) =>
        Assert.Null(RewriteAnswer.Parse(answer));

    [Fact]
    public void Over64KB_IsNull()
    {
        var answer = $$"""{"bullets":[{"id":"b1","text":"{{new string('a', 64 * 1024)}}"}]}""";

        Assert.Null(RewriteAnswer.Parse(answer));
    }

    [Fact]
    public void Schema_ForbidsExtraProperties_AtEveryLevel()
    {
        using var schema = JsonDocument.Parse(RewriteAnswer.JsonSchema);
        var root = schema.RootElement;
        var item = root.GetProperty("properties").GetProperty("bullets").GetProperty("items");

        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        Assert.False(item.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["id", "text"], item.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public void Extract_Takes_TheFirstFencedBlock()
    {
        const string answer = "Aqui está:\r\n```JSON\r\n{\"bullets\":[]}\r\n```\r\nSe quiser {ajustes}, diga.";

        Assert.Empty(RewriteAnswer.Parse(RewriteAnswer.Extract(answer))!);
    }

    [Fact]
    public void Extract_Takes_AFenceWithoutLanguage()
    {
        const string answer = "```\n{\"bullets\":[{\"id\":\"b1\",\"text\":\"x\"}]}\n```";

        Assert.Single(RewriteAnswer.Parse(RewriteAnswer.Extract(answer))!);
    }

    [Fact]
    public void Extract_Falls_Back_ToTheBraceSpan() =>
        Assert.Empty(RewriteAnswer.Parse(RewriteAnswer.Extract("Resultado: {\"bullets\":[]} pronto"))!);

    [Fact]
    public void Extract_Leaves_PlainJson_AsItIs() =>
        Assert.Equal("{\"bullets\":[]}", RewriteAnswer.Extract("  {\"bullets\":[]}\n"));

    [Fact]
    public void Extract_Does_Not_Loosen_TheShape() =>
        Assert.Null(RewriteAnswer.Parse(RewriteAnswer.Extract(
            "```json\n{\"bullets\":[],\"note\":\"oi\"}\n```")));

    [Fact]
    public void Extract_Of_TextWithoutJson_IsNotAnAnswer() =>
        Assert.Null(RewriteAnswer.Parse(RewriteAnswer.Extract("não sei")));
}
