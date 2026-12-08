using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Application.Jobs;

/// <summary>
/// One job, ready to be rendered.
/// </summary>
/// <remarks>
/// <para>
/// The whole of this class is the sanitising step, and that is the point of it existing. The store
/// returns the provider's Markdown as it was stored — <c>docs/adr/0013</c> explains why it is not
/// sanitised on the way in — and somebody has to make it safe on the way out. Putting it here means
/// one place does it, rather than each endpoint that ever serves an advert doing it correctly.
/// </para>
/// <para>
/// It is not a pass-through: what comes out of here is a different value from what went in, and the
/// advert is the largest piece of untrusted text in the system.
/// </para>
/// </remarks>
public sealed class JobReader
{
    private readonly IJobDetailStore _store;
    private readonly IMarkdownSanitizer _sanitizer;

    public JobReader(IJobDetailStore store, IMarkdownSanitizer sanitizer)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sanitizer);

        _store = store;
        _sanitizer = sanitizer;
    }

    /// <summary>
    /// The job with this slug, its advert sanitised, or <see langword="null"/> when there is none.
    /// </summary>
    /// <remarks>
    /// An advert the sanitiser could make nothing of comes back as <see langword="null"/> rather
    /// than as an error: a job with no readable description still has a title, skills, a score and
    /// a link to apply, and refusing to show any of that would serve the reader worse than the
    /// missing paragraph does.
    /// </remarks>
    public async Task<JobDetail?> FindAsync(string slug, CancellationToken cancellationToken)
    {
        var job = await _store.FindAsync(slug, cancellationToken).ConfigureAwait(false);

        if (job is null)
        {
            return null;
        }

        return job with { DescriptionMarkdown = _sanitizer.Sanitize(job.DescriptionMarkdown) };
    }
}
