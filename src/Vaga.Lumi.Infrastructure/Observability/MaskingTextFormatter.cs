using Serilog.Events;
using Serilog.Formatting;

namespace Vaga.Lumi.Infrastructure.Observability;

/// <summary>
/// Renders a log event with another formatter, then redacts the result before it is written.
/// </summary>
/// <remarks>
/// The choke point. Everything a log event can carry — the rendered message, every property, the
/// exception and its stack — becomes text here, in one place, before anything reaches a sink. A
/// per-call-site approach protects the lines somebody remembered to protect; this one does not
/// depend on remembering.
/// </remarks>
public sealed class MaskingTextFormatter : ITextFormatter
{
    private readonly ITextFormatter _inner;
    private readonly SensitiveDataMasker _masker;

    public MaskingTextFormatter(ITextFormatter inner, SensitiveDataMasker masker)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(masker);

        _inner = inner;
        _masker = masker;
    }

    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);

        // Rendered into a buffer rather than straight to the sink, which costs an allocation per
        // event. That is the price of the guarantee: a formatter that streamed to the output could
        // only redact what it had not written yet.
        using var buffer = new StringWriter();

        _inner.Format(logEvent, buffer);

        output.Write(_masker.Mask(buffer.ToString()));
    }
}
