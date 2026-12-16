using System.Text;
using System.Text.Json;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Application.Tailoring;

/// <summary>
/// Reads a model's answer, in the one shape it was asked for and no other.
/// </summary>
/// <remarks>
/// Strict on purpose: an object with a <c>bullets</c> array of objects holding exactly a string
/// <c>id</c> and a string <c>text</c>. Anything else — an extra property, a code fence, prose
/// around the JSON — is not an answer to the question asked, and the row fails rather than the
/// parser guessing which part was meant.
/// </remarks>
public static class RewriteAnswer
{
    /// <summary>The largest answer read, in UTF-8 bytes. Forty lines of 400 characters fit with room.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>The JSON schema handed to providers that enforce one.</summary>
    public const string JsonSchema = """
        {
          "type": "object",
          "properties": {
            "bullets": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "id": { "type": "string" },
                  "text": { "type": "string" }
                },
                "required": ["id", "text"],
                "additionalProperties": false
              }
            }
          },
          "required": ["bullets"],
          "additionalProperties": false
        }
        """;

    /// <summary>
    /// The JSON inside an answer pasted from a chat assistant: the body of the first fenced code
    /// block, or else the span from the first <c>{</c> to the last <c>}</c>, or else the text
    /// itself.
    /// </summary>
    /// <remarks>
    /// Only the envelope is forgiven. What comes out still goes through <see cref="Parse"/>, as
    /// strictly as a model's answer does; a fence is looked for first because the sentence after
    /// one may itself hold a brace.
    /// </remarks>
    public static string Extract(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        var lines = answer.ReplaceLineEndings("\n").Split('\n');
        var open = Array.FindIndex(lines, line => line.TrimStart().StartsWith("```", StringComparison.Ordinal));

        if (open >= 0)
        {
            var close = Array.FindIndex(lines, open + 1, line => line.TrimStart().StartsWith("```", StringComparison.Ordinal));

            if (close > open)
            {
                return string.Join('\n', lines[(open + 1)..close]).Trim();
            }
        }

        var first = answer.IndexOf('{', StringComparison.Ordinal);
        var last = answer.LastIndexOf('}');

        return first >= 0 && last > first ? answer[first..(last + 1)] : answer.Trim();
    }

    /// <summary>The lines in the answer, or <see langword="null"/> when it is not in the shape asked for.</summary>
    public static IReadOnlyList<RewriteLine>? Parse(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (answer.Length == 0 || Encoding.UTF8.GetByteCount(answer) > MaxBytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(answer);

            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<RewriteLine>? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !HasExactly(root, "bullets")
            || root.GetProperty("bullets") is not { ValueKind: JsonValueKind.Array } bullets)
        {
            return null;
        }

        var lines = new List<RewriteLine>();

        foreach (var item in bullets.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !HasExactly(item, "id", "text")
                || item.GetProperty("id") is not { ValueKind: JsonValueKind.String } id
                || item.GetProperty("text") is not { ValueKind: JsonValueKind.String } text)
            {
                return null;
            }

            lines.Add(new RewriteLine(id.GetString()!, text.GetString()!));
        }

        return lines;
    }

    private static bool HasExactly(JsonElement element, params string[] names)
    {
        var seen = element.EnumerateObject().Select(property => property.Name).ToList();

        return seen.Count == names.Length && names.All(seen.Contains);
    }
}
