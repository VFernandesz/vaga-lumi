namespace Vaga.Lumi.Domain.Resumes;

/// <summary>
/// The two checks every text field on a résumé needs: it is there, and it is not too long.
/// </summary>
/// <remarks>
/// A helper rather than the same six lines in a dozen factories. The point is not brevity — it is
/// that trimming and bounding happen in one place, so no field can accidentally be stored untrimmed
/// and make two identical résumés compare as different, which is what decides whether saving
/// creates a version.
/// </remarks>
internal static class ResumeText
{
    /// <summary>
    /// A field that has to be filled in, trimmed.
    /// </summary>
    /// <param name="value">What was typed.</param>
    /// <param name="maxLength">The bound.</param>
    /// <param name="parameterName">The field, for the exception.</param>
    /// <param name="what">How to name it in the message, capitalised: <c>"A company"</c>.</param>
    /// <exception cref="ArgumentException">When it is blank or over the bound.</exception>
    public static string Required(
        string value,
        int maxLength,
        string parameterName,
        string what)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);

        var trimmed = value.Trim();

        return trimmed.Length <= maxLength
            ? trimmed
            : throw new ArgumentException(
                $"{what} cannot exceed {maxLength} characters.",
                parameterName);
    }

    /// <summary>
    /// A field that may be left out, trimmed, with blank folded to <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Blank becomes null rather than an empty string, so "not stated" has one representation. Two
    /// of them would show up as a résumé that differs from itself — and the one thing the PDF must
    /// not do is print an empty line where a phone number would be.
    /// </remarks>
    /// <exception cref="ArgumentException">When it is over the bound.</exception>
    public static string? Optional(
        string? value,
        int maxLength,
        string parameterName,
        string what)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();

        return trimmed.Length <= maxLength
            ? trimmed
            : throw new ArgumentException(
                $"{what} cannot exceed {maxLength} characters.",
                parameterName);
    }
}
