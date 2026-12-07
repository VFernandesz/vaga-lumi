using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Observability;

namespace Vaga.Lumi.IntegrationTests.Observability;

/// <summary>
/// The choke point every log event passes before it leaves the process.
/// </summary>
/// <remarks>
/// These tests go through a real <see cref="Logger"/> rather than hand-built log events, because
/// the question is not whether the formatter can redact a string — the masker's own tests answer
/// that — but whether a secret can reach the output by some route the formatter does not cover:
/// a property, an exception, a destructured object, a template that was interpolated before
/// Serilog ever saw it.
/// </remarks>
public sealed class MaskingTextFormatterTests
{
    private const string ClientSecret = "placeholder-client-secret-not-real";
    private const string Email = "owner@example.com";
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    /// <summary>
    /// Captures what the sink would write, with the set-up the hosts use: the same formatter, the
    /// same destructuring policy, the same registered literal.
    /// </summary>
    private static string Capture(Action<ILogger> write, bool json = true)
    {
        using var buffer = new StringWriter();
        var masker = new SensitiveDataMasker([ClientSecret]);

        var inner = json
            ? (Serilog.Formatting.ITextFormatter)new CompactJsonFormatter()
            : new MessageTemplateTextFormatter(
                "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}",
                formatProvider: null);

        using var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Destructure.With(new SensitiveDestructuringPolicy())
            .WriteTo.Sink(new BufferSink(new MaskingTextFormatter(inner, masker), buffer))
            .CreateLogger();

        write(logger);

        return buffer.ToString();
    }

    /// <summary>
    /// The smallest sink that exercises the real formatter. A package exists for writing to a
    /// TextWriter; a dependency added for one line of test plumbing is not worth it.
    /// </summary>
    private sealed class BufferSink(Serilog.Formatting.ITextFormatter formatter, TextWriter output)
        : Serilog.Core.ILogEventSink
    {
        public void Emit(LogEvent logEvent) => formatter.Format(logEvent, output);
    }

    [Fact]
    public void A_SecretInAProperty_DoesNotReachTheOutput()
    {
        var output = Capture(log => log.Information("saving for {Email}", Email));

        Assert.DoesNotContain(Email, output, StringComparison.Ordinal);
        Assert.Contains("saving for", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The case the glossary warns about: the value is pasted into the string before Serilog sees
    /// anything, so there is no property to redact. Only a formatter that works on rendered text
    /// catches this.
    /// </summary>
    [Fact]
    public void A_SecretInterpolatedIntoTheMessage_DoesNotReachTheOutput()
    {
#pragma warning disable CA2254 // Interpolation is the mistake under test.
        var output = Capture(log => log.Information($"saving for {Email}"));
#pragma warning restore CA2254

        Assert.DoesNotContain(Email, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// An exception message is text nobody writes deliberately and nobody reviews, which is what
    /// makes it worth covering. The message used here is constructed rather than taken from a real
    /// driver failure: Npgsql's own connection errors name the host and not the password.
    /// </summary>
    [Fact]
    public void A_SecretInsideAnException_DoesNotReachTheOutput()
    {
        var error = new InvalidOperationException(
            $"could not connect with Password=placeholder-db-password for {Email}");

        var output = Capture(log => log.Error(error, "start-up failed"));

        Assert.DoesNotContain("placeholder-db-password", output, StringComparison.Ordinal);
        Assert.DoesNotContain(Email, output, StringComparison.Ordinal);
        Assert.Contains("start-up failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_SecretInsideAnInnerException_DoesNotReachTheOutput()
    {
        var error = new InvalidOperationException(
            "start-up failed",
            new InvalidOperationException($"the token {Token} was refused"));

        var output = Capture(log => log.Error(error, "could not start"));

        Assert.DoesNotContain(Token, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The registered literal, which no pattern could catch. This is the test that fails if the
    /// set-up stops reading the client secret out of configuration.
    /// </summary>
    [Fact]
    public void A_RegisteredLiteral_DoesNotReachTheOutput()
    {
        var output = Capture(log => log.Warning(
            "exchange refused for {Secret}",
            ClientSecret));

        Assert.DoesNotContain(ClientSecret, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>ToString</c> on the value object already returns the marker, which covers <c>{Token}</c>.
    /// This is the other door: <c>{@Token}</c> takes the object apart and reaches the private
    /// field, so the destructuring policy has to refuse it.
    /// </summary>
    [Fact]
    public void A_DestructuredTokenObject_DoesNotRevealItsField()
    {
        var token = ProviderToken.Create(Token);

        var output = Capture(log => log.Information("probing with {@Token}", token));

        Assert.DoesNotContain(Token, output, StringComparison.Ordinal);

        // The type name survives, which is what makes the line still worth reading.
        Assert.Contains(nameof(ProviderToken), output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_PlainTokenObject_DoesNotRevealItsValue()
    {
        var token = ProviderToken.Create(Token);

        var output = Capture(log => log.Information("probing with {Token}", token));

        Assert.DoesNotContain(Token, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Both output shapes go through the same formatter, so neither environment is the one where
    /// masking happens not to apply.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothOutputShapes_AreMasked(bool json)
    {
        var output = Capture(
            log => log.Information("saving for {Email} with {Token}", Email, Token),
            json);

        Assert.DoesNotContain(Email, output, StringComparison.Ordinal);
        Assert.DoesNotContain("rbj_", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Masking must not corrupt the structure: a log nobody can parse is a log nobody reads.
    /// </summary>
    [Fact]
    public void TheJsonOutput_StaysParseable_AfterMasking()
    {
        var output = Capture(log => log.Information(
            "saving for {Email} with {Token}",
            Email,
            Token));

        var document = System.Text.Json.JsonDocument.Parse(output.Trim());

        Assert.Equal(
            "saving for {Email} with {Token}",
            document.RootElement.GetProperty("@mt").GetString());
        Assert.Equal(SensitiveDataMasker.Redacted, document.RootElement.GetProperty("Email").GetString());
    }

    [Fact]
    public void AnOrdinaryLine_IsLeftReadable()
    {
        var output = Capture(log => log.Information(
            "{Method} {Path} responded {Status}",
            "GET",
            "/health/live",
            200));

        Assert.Contains("/health/live", output, StringComparison.Ordinal);
        Assert.Contains("200", output, StringComparison.Ordinal);
    }
}
