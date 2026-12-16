using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Vaga.Lumi.Domain.Skills;

/// <summary>
/// One known skill: its canonical key and the spelling a screen should show.
/// </summary>
public sealed record KnownSkill(SkillKey Key, string DisplayName);

/// <summary>
/// Turns the many spellings of a skill into one key, and gives a key its display name.
/// </summary>
/// <remarks>
/// <para>
/// Two steps, in this order. First a fold that needs no table: trimmed, lower cased, accents
/// dropped, internal whitespace collapsed. Then a lookup in a curated table of synonyms, which is
/// what makes <c>.NET Core</c> and <c>dotnet</c> the same skill. A name the table does not know
/// keeps its folded form as its key, so an unknown skill still matches itself across spellings that
/// differ only in case or accent — it simply gains no synonyms.
/// </para>
/// <para>
/// The fold deliberately keeps punctuation. Stripping it is the obvious next step and it is wrong:
/// <c>C#</c> and <c>C++</c> both become <c>c</c> and collide with the C language, turning a
/// precision problem into three wrong answers. What unites different spellings is the table, which
/// is curated and tested — not a guess applied to every input.
/// </para>
/// <para>
/// The table is a claim about the world, so it errs towards recall where the merge is beyond doubt
/// (<c>Postgres</c> is PostgreSQL) and leaves the doubtful pairs apart: AngularJS is not Angular,
/// and nothing here makes Java and JavaScript the same skill. It is expected to grow; see
/// <c>docs/adr/0014</c>.
/// </para>
/// </remarks>
public static class SkillVocabulary
{
    /// <summary>
    /// The curated table. Each entry is a canonical key, the display name for it, and the other
    /// spellings that mean it. The key itself is always an alias of itself — added when the lookup
    /// is built, so the two cannot drift.
    /// </summary>
    /// <remarks>
    /// Entries with no aliases are here for their display name alone, which is reason enough: a
    /// profile should read <c>PostgreSQL</c> and <c>AWS</c>, not <c>postgresql</c> and <c>aws</c>.
    /// </remarks>
    private static readonly (string Key, string DisplayName, string[] Aliases)[] Table =
    [
        ("dotnet", ".NET", [".net", ".net core", ".net framework", "dot net", "dotnet core", "net core", "netcore"]),
        ("csharp", "C#", ["c#", "c sharp", "c-sharp"]),
        ("aspnet", "ASP.NET", ["asp.net", "asp.net core", "asp net", "aspnet core", "aspnetcore"]),
        ("ef-core", "Entity Framework Core", ["ef", "ef core", "efcore", "entity framework", "entity framework core", "entityframework", "entityframeworkcore"]),
        ("javascript", "JavaScript", ["js"]),
        ("typescript", "TypeScript", ["ts"]),
        ("nodejs", "Node.js", ["node", "node.js", "node js"]),
        ("react", "React", ["react.js", "react js", "reactjs"]),
        ("nextjs", "Next.js", ["next", "next.js", "next js"]),
        ("vuejs", "Vue.js", ["vue", "vue.js", "vue js"]),
        ("angular", "Angular", []),
        ("python", "Python", []),
        ("java", "Java", []),
        ("kotlin", "Kotlin", []),
        ("go", "Go", ["golang", "go lang"]),
        ("php", "PHP", []),
        ("ruby", "Ruby", []),
        ("rails", "Ruby on Rails", ["ruby on rails", "rubyonrails"]),
        ("rust", "Rust", []),
        ("elixir", "Elixir", []),
        ("postgresql", "PostgreSQL", ["pgsql", "postgre", "postgre sql", "postgres", "postgres sql", "psql"]),
        ("mysql", "MySQL", ["my sql"]),
        ("sql-server", "SQL Server", ["microsoft sql server", "ms sql", "ms sql server", "mssql", "sql server", "sqlserver"]),
        ("mongodb", "MongoDB", ["mongo", "mongo db"]),
        ("redis", "Redis", []),
        ("elasticsearch", "Elasticsearch", ["elastic search"]),
        ("rabbitmq", "RabbitMQ", ["rabbit mq"]),
        ("kafka", "Apache Kafka", ["apache kafka"]),
        ("docker", "Docker", []),
        ("kubernetes", "Kubernetes", ["k8s"]),
        ("terraform", "Terraform", []),
        ("aws", "AWS", ["amazon web services"]),
        ("azure", "Azure", ["microsoft azure", "ms azure"]),
        ("gcp", "Google Cloud", ["google cloud", "google cloud platform"]),
        ("graphql", "GraphQL", []),
        ("sql", "SQL", []),
        ("git", "Git", []),
    ];

    private static readonly FrozenDictionary<string, string> Aliases = BuildAliases();

    private static readonly FrozenDictionary<string, string> DisplayNames = BuildDisplayNames();

    /// <summary>
    /// Every skill the table knows, for a screen that offers them and for the tests that keep the
    /// table honest.
    /// </summary>
    public static IReadOnlyList<KnownSkill> Known { get; } =
        [.. Table.Select(entry => new KnownSkill(
            SkillKey.FromCanonical(entry.Key),
            entry.DisplayName))];

    /// <summary>
    /// Folds a name and resolves its synonyms, returning the canonical key's value.
    /// </summary>
    /// <remarks>
    /// Returns a bare string rather than a <see cref="SkillKey"/> because <see cref="SkillKey.From"/>
    /// is its only caller and owns the validation. The empty string is a possible answer, for a name
    /// that folds away to nothing.
    /// </remarks>
    internal static string Canonicalize(string name)
    {
        var folded = Fold(name);

        return Aliases.TryGetValue(folded, out var canonical) ? canonical : folded;
    }

    /// <summary>
    /// The display name for a key, or <see langword="null"/> when the table does not know it.
    /// </summary>
    /// <remarks>
    /// Null rather than the key's own value, so the caller can show what the person actually typed.
    /// A skill this table has never heard of is better displayed as <c>Gleam</c>, the way it was
    /// entered, than as <c>gleam</c>, the way it is stored.
    /// </remarks>
    public static string? DisplayFor(SkillKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return DisplayNames.TryGetValue(key.Value, out var display) ? display : null;
    }

    /// <summary>
    /// Every spelling the table knows for each skill — the key, the display name and the aliases —
    /// folded the way <see cref="Fold"/> folds text, for a caller looking for skills named in prose.
    /// </summary>
    internal static IReadOnlyList<(string Key, IReadOnlyList<string> Terms)> Spellings { get; } =
        [.. Table.Select<(string Key, string DisplayName, string[] Aliases), (string, IReadOnlyList<string>)>(entry => (
            entry.Key,
            [.. new[] { entry.Key, entry.DisplayName }
                .Concat(entry.Aliases)
                .Select(Fold)
                .Distinct(StringComparer.Ordinal)]))];

    /// <summary>Folds prose the way the table's spellings are folded, so the two can be compared.</summary>
    internal static string FoldText(string text) => Fold(text);

    /// <summary>
    /// Trims, lower cases, drops accents and collapses internal whitespace.
    /// </summary>
    /// <remarks>
    /// Decomposing to <see cref="NormalizationForm.FormD"/> and dropping the combining marks is what
    /// makes <c>Sênior</c> and <c>senior</c> one word. It is applied to the table's own aliases as
    /// well as to input, so an alias can be written the way a person would write it.
    /// </remarks>
    private static string Fold(string name)
    {
        var decomposed = name.Trim().Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        var pendingSpace = false;

        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                // Held back rather than written, so a trailing run of spaces leaves nothing behind
                // and an internal run becomes exactly one.
                pendingSpace = folded.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                folded.Append(' ');
                pendingSpace = false;
            }

            folded.Append(char.ToLowerInvariant(character));
        }

        // Back to composed form: the key is stored and compared as text, and two keys that differ
        // only in decomposition would be two keys.
        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Builds the alias lookup, folding each alias so the table can spell them naturally.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When one alias is claimed twice. Deliberately fatal, at the first use of this type: an alias
    /// pointing at two canonical skills has no right answer, and silently keeping one of them would
    /// mean a typo in the table changes what a profile matches, with nothing to notice it.
    /// </exception>
    private static FrozenDictionary<string, string> BuildAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, _, spellings) in Table)
        {
            aliases.Add(Fold(key), key);

            foreach (var folded in spellings.Select(Fold))
            {
                if (!aliases.TryAdd(folded, key))
                {
                    throw new InvalidOperationException(
                        $"The skill alias '{folded}' is claimed by both "
                        + $"'{aliases[folded]}' and '{key}'.");
                }
            }
        }

        return aliases.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, string> BuildDisplayNames() =>
        Table.ToFrozenDictionary(
            entry => entry.Key,
            entry => entry.DisplayName,
            StringComparer.Ordinal);
}
