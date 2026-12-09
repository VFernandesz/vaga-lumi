namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// Reads an enum's name off the wire, and only its name.
/// </summary>
/// <remarks>
/// <para>
/// Every enum in this API travels as its own name — <c>"Mid"</c>, <c>"InProcess"</c>,
/// <c>"NoReply"</c> — in a query string, a path or a JSON body. This is the one place that turns
/// such a word back into a value, so the rule below is enforced once rather than per contract.
/// </para>
/// <para>
/// <c>Enum.TryParse</c> alone would take two kinds of input this API does not offer. A number
/// outside the enum — <c>?level=99</c> — it accepts and <c>Enum.IsDefined</c> then refuses. A
/// number inside it — <c>?level=1</c> — passes both, and means whichever member happens to sit at
/// that position: an implementation detail promoted to a public contract, and one that would
/// quietly change the meaning of a saved link the day the enum is reordered. So the word is
/// matched against the names, which makes the check on the parsed value redundant rather than
/// load-bearing.
/// </para>
/// </remarks>
internal static class EnumWords
{
    /// <summary>Whether the text is one of the enum's names, case ignored.</summary>
    public static bool TryRead<T>(string? value, out T parsed)
        where T : struct, Enum
    {
        parsed = default;

        return value is not null
            && Array.Exists(
                Names<T>.All,
                name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            && Enum.TryParse(value, ignoreCase: true, out parsed);
    }

    /// <summary>The words this API accepts, in the spelling it answers with.</summary>
    public static string[] NamesOf<T>()
        where T : struct, Enum => Names<T>.All;

    /// <summary>
    /// The accepted words as one phrase, for a refusal that says what would have worked.
    /// </summary>
    /// <remarks>
    /// Built from the enum rather than written out, so a new member cannot be missing from the
    /// help the day it is added.
    /// </remarks>
    public static string List<T>()
        where T : struct, Enum =>
        string.Join(", ", Names<T>.All.Select(name => name.ToLowerInvariant()));

    /// <summary>The names of one enum, read once.</summary>
    private static class Names<T>
        where T : struct, Enum
    {
        public static readonly string[] All = Enum.GetNames<T>();
    }
}
