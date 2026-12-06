using Microsoft.Extensions.Configuration;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Observability;

namespace Vaga.Lumi.IntegrationTests.Observability;

/// <summary>
/// Pins the link between configuration and the masker.
/// </summary>
/// <remarks>
/// The literal rules only work on values the set-up was told about, and it is told by reading two
/// configuration keys. Nothing else would notice if a key were renamed: the application would
/// start, log happily, and quietly stop redacting the one secret no pattern can recognise.
/// </remarks>
public sealed class LoggingSetupTests
{
    private const string ClientSecret = "placeholder-client-secret-not-real";
    private const string DatabasePassword = "a-generated-database-password";

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s =>
                new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

    [Fact]
    public void TheClientSecret_IsReadFromConfiguration_AndRedacted()
    {
        var masker = LoggingExtensions.CreateMasker(
            Configuration(("Auth:ClientSecret", ClientSecret)));

        Assert.DoesNotContain(ClientSecret, masker.Mask($"failed with {ClientSecret}"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Taken from the connection string by parsing it, so the password is redacted anywhere it
    /// later appears — not only inside a connection string, where a pattern would also catch it.
    /// </summary>
    [Fact]
    public void TheDatabasePassword_IsTakenFromTheConnectionString_AndRedactedOnItsOwn()
    {
        var masker = LoggingExtensions.CreateMasker(Configuration((
            $"ConnectionStrings:{DependencyInjection.ConnectionStringName}",
            $"Host=db;Database=vagalumi;Username=vagalumi;Password={DatabasePassword}")));

        var masked = masker.Mask($"the value {DatabasePassword} appeared alone");

        Assert.DoesNotContain(DatabasePassword, masked, StringComparison.Ordinal);
    }

    [Fact]
    public void BothSecrets_AreRegistered_Together()
    {
        var masker = LoggingExtensions.CreateMasker(Configuration(
            ("Auth:ClientSecret", ClientSecret),
            ($"ConnectionStrings:{DependencyInjection.ConnectionStringName}",
                $"Host=db;Username=vagalumi;Password={DatabasePassword}")));

        var masked = masker.Mask($"{ClientSecret} and {DatabasePassword}");

        Assert.DoesNotContain(ClientSecret, masked, StringComparison.Ordinal);
        Assert.DoesNotContain(DatabasePassword, masked, StringComparison.Ordinal);
    }

    /// <summary>
    /// A host with neither key still gets a working masker: the pattern rules do not depend on
    /// configuration, so the shapes are redacted even before anything is registered.
    /// </summary>
    [Fact]
    public void WithNoConfiguration_ThePatternRulesStillApply()
    {
        var masker = LoggingExtensions.CreateMasker(Configuration());

        Assert.DoesNotContain(
            "owner@example.com",
            masker.Mask("signed in as owner@example.com"),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A connection string the provider cannot parse must not stop the logger from being built.
    /// Start-up fails on it elsewhere, with a better message than one from the logging set-up.
    /// </summary>
    [Fact]
    public void AnUnparseableConnectionString_DoesNotBreakTheSetUp()
    {
        var masker = LoggingExtensions.CreateMasker(Configuration((
            $"ConnectionStrings:{DependencyInjection.ConnectionStringName}",
            "this is not a connection string = = ;;")));

        Assert.NotNull(masker);
    }
}
