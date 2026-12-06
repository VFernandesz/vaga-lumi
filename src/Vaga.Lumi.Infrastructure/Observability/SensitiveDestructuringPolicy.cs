using Serilog.Core;
using Serilog.Events;

namespace Vaga.Lumi.Infrastructure.Observability;

/// <summary>
/// Refuses to take an object apart when its type is one that holds a secret.
/// </summary>
/// <remarks>
/// <para>
/// Serilog's <c>@</c> operator reads an object's properties, including ones no
/// <see cref="object.ToString"/> would ever show. <c>ProviderToken.ToString</c> returns the
/// redacted marker, which protects <c>{Token}</c> and does nothing for <c>{@Token}</c> — that form
/// reaches the private field directly. This closes the second door.
/// </para>
/// <para>
/// A named list, which is an exclusion list, and exclusion lists only protect against what someone
/// remembered. It is the inner of three rings, not the outer one: the masker downstream still sees
/// the rendered text, so a type added later without being listed here is caught by shape even
/// while it is unlisted.
/// </para>
/// </remarks>
public sealed class SensitiveDestructuringPolicy : IDestructuringPolicy
{
    private static readonly HashSet<string> SensitiveTypeNames = new(StringComparer.Ordinal)
    {
        "ProviderToken",
        "ProviderCredential",
        "SaveRebaseTokenRequest",
        "AuthOptions",
        "UserSession",
        "GitHubEmail",
    };

    public bool TryDestructure(
        object value,
        ILogEventPropertyValueFactory propertyValueFactory,
        out LogEventPropertyValue result)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (!SensitiveTypeNames.Contains(value.GetType().Name))
        {
            result = null!;
            return false;
        }

        // The type name survives, the contents do not. "a ProviderToken was logged here" is useful
        // when reading the log and gives nothing away.
        result = new ScalarValue($"{value.GetType().Name}({SensitiveDataMasker.Redacted})");
        return true;
    }
}
