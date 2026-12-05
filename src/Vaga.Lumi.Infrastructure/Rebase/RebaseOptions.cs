namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Settings for the Rebase Jobs API client.
/// </summary>
public sealed class RebaseOptions
{
    public const string SectionName = "Rebase";

    /// <summary>
    /// Root of the API. Configured rather than hard-coded so a test can point the client at a stub.
    /// </summary>
    public string BaseAddress { get; set; } = "https://rebasedev.com.br/api/v1/";

    /// <summary>
    /// How long a single call may take. The probe runs while a user waits on a form, so it fails
    /// fast rather than holding the request open.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The base address as a <see cref="Uri"/>, with the trailing slash it needs.
    /// </summary>
    /// <remarks>
    /// <see cref="HttpClient"/> resolves a relative request URI against the base the way a browser
    /// resolves a link: without the trailing slash, <c>https://host/api/v1</c> plus
    /// <c>eu/skills</c> gives <c>https://host/api/eu/skills</c> — the last segment is treated as a
    /// document and replaced. That produces a 404 that looks like a rejected token, so the slash is
    /// added here instead of being left to whoever writes the configuration.
    /// </remarks>
    public Uri ResolvedBaseAddress =>
        new(BaseAddress.EndsWith('/') ? BaseAddress : BaseAddress + '/');

    /// <summary>
    /// Whether the settings are usable. Checked at registration rather than at the first call, so a
    /// typo in configuration is a start-up failure and not a token that mysteriously never validates.
    /// </summary>
    /// <remarks>
    /// HTTPS is required, not merely preferred: the token travels in the <c>Authorization</c> header
    /// of every call, so a plain-HTTP base address would put it on the wire in clear text. A test
    /// stub therefore has to serve HTTPS too, which is the right default to make awkward to break.
    /// </remarks>
    public bool IsValid() =>
        Uri.TryCreate(BaseAddress, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && Timeout > TimeSpan.Zero
        && Timeout <= TimeSpan.FromMinutes(1);
}
