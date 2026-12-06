using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog;
using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace Vaga.Lumi.Infrastructure.Observability;

public static class LoggingExtensions
{
    /// <summary>
    /// The configuration section holding the OAuth client secret, which is registered with the
    /// masker as a literal. Duplicated from the API's options rather than referenced, because
    /// Infrastructure does not depend on the API — and a key that drifts fails loudly in the test
    /// that pins it.
    /// </summary>
    private const string ClientSecretKey = "Auth:ClientSecret";

    private const string OutputTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Replaces the default logger with Serilog, writing to the console through the masking
    /// formatter.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both hosts call this, so there is one logging set-up rather than two that drift. Levels come
    /// from the <c>Serilog</c> configuration section, so an operator can turn the volume up without
    /// a rebuild — but the sink and its formatter are wired here, in code, and not read from
    /// configuration. That is deliberate: an unmasked console sink should not be one JSON key away.
    /// Configuration can still add a sink of its own; what it cannot do is take this one away or
    /// unwrap it.
    /// </para>
    /// <para>
    /// Compact JSON outside Development, because a log worth searching is a log of fields rather
    /// than sentences. In Development it is the readable one-line form, since the reader is a
    /// person watching a terminal.
    /// </para>
    /// </remarks>
    public static TBuilder AddVagaLumiLogging<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        var masker = CreateMasker(builder.Configuration);
        var development = builder.Environment.IsDevelopment();

        ITextFormatter inner = development
            ? new MessageTemplateTextFormatter(OutputTemplate, formatProvider: null)
            : new CompactJsonFormatter();

        // Nothing else writes to the console: the default providers go, so there is no second,
        // unmasked path out of the process.
        builder.Logging.ClearProviders();

        builder.Services.AddSerilog((_, configuration) => configuration
            .ReadFrom.Configuration(builder.Configuration)
            .Destructure.With(new SensitiveDestructuringPolicy())
            .WriteTo.Console(new MaskingTextFormatter(inner, masker)));

        return builder;
    }

    /// <summary>
    /// Collects the values this instance knows are secret.
    /// </summary>
    /// <remarks>
    /// Read once at start-up and held in memory, where configuration already holds them. The point
    /// of registering them is that neither has a recognisable shape — a client secret is hex, a
    /// database password is whatever was generated — so no pattern could catch them.
    /// </remarks>
    internal static SensitiveDataMasker CreateMasker(IConfiguration configuration)
    {
        var secrets = new List<string?>
        {
            configuration[ClientSecretKey],
        };

        var connectionString = configuration.GetConnectionString(
            DependencyInjection.ConnectionStringName);

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            // Parsed rather than pattern-matched, so the password is masked wherever it appears
            // later, including on its own and not only inside a connection string.
            try
            {
                secrets.Add(new NpgsqlConnectionStringBuilder(connectionString).Password);
            }
            catch (ArgumentException)
            {
                // An unparseable connection string is the host's problem to report, not this
                // method's. Start-up fails on it elsewhere; here it simply contributes no literal.
            }
        }

        return new SensitiveDataMasker(secrets);
    }
}
