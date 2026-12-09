using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Finds and decrypts the current scope's Rebase token.
/// </summary>
/// <remarks>
/// <para>
/// The one place in the solution where a stored token becomes a usable one. Everything that calls
/// the provider on a user's behalf goes through here, which is what makes security rule 2 a
/// property of a single file rather than a habit each caller has to keep: the ports above —
/// <c>ICatalogSource</c>, <c>IInterestPublisher</c> — take no token and can hand none out.
/// </para>
/// <para>
/// There is no user parameter. The credential is found through the global query filter, so whose
/// token it is follows from the scope the caller established, exactly as every other personal read
/// does. A caller that forgot finds nothing rather than somebody else's.
/// </para>
/// <para>
/// Internal and scoped. It holds the context, so it lives and dies with the scope the context
/// belongs to, and the plaintext it returns is never stored on it.
/// </para>
/// </remarks>
internal sealed partial class CurrentUserRebaseToken
{
    private readonly AppDbContext _context;
    private readonly ProviderCredentialProtector _protector;
    private readonly ILogger<CurrentUserRebaseToken> _logger;

    public CurrentUserRebaseToken(
        AppDbContext context,
        ProviderCredentialProtector protector,
        ILogger<CurrentUserRebaseToken> logger)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(logger);

        _context = context;
        _protector = protector;
        _logger = logger;
    }

    /// <summary>
    /// The current user's token, or <see langword="null"/> when there is none that can be used.
    /// </summary>
    /// <remarks>
    /// One answer for three situations — nothing stored, a ciphertext that no longer decrypts, and
    /// plaintext the value object refuses — because they lead to the same place: a person has to
    /// supply a token again. Which of the three it was is in the log, at the level each deserves.
    /// </remarks>
    public async Task<ProviderToken?> ResolveAsync(CancellationToken cancellationToken)
    {
        // AsNoTracking and a projection to the one column needed: this is a read, and the less of a
        // credential that is materialised the less there is to leak.
        var ciphertext = await _context.ProviderCredentials
            .AsNoTracking()
            .Where(credential => credential.Provider == CredentialProvider.Rebase)
            .Select(credential => credential.TokenCiphertext)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (ciphertext is null)
        {
            LogNoCredential(_logger);

            return null;
        }

        var plaintext = _protector.Unprotect(CredentialProvider.Rebase, ciphertext);

        if (plaintext is null)
        {
            // A revoked or lost Data Protection key, or a tampered row. The stored value can never
            // be read again, so the only way forward is a new token from the user — the same
            // conclusion as a stored token the provider rejects.
            LogUndecryptable(_logger);

            return null;
        }

        try
        {
            return ProviderToken.Create(plaintext);
        }
        catch (ArgumentException)
        {
            // The value object refuses what it would not have accepted on the way in. Reaching here
            // means the row predates a rule change or was written by something else. The exception
            // is not logged: its message quotes the rule, and its data is the token.
            LogUnusableToken(_logger);

            return null;
        }
    }

    // None of these takes a string, so no part of a token or a ciphertext can reach a log line
    // through them (security rule 10).

    [LoggerMessage(
        EventId = 1301,
        Level = LogLevel.Warning,
        Message = "No Rebase credential is stored for the user this scope belongs to.")]
    private static partial void LogNoCredential(ILogger logger);

    [LoggerMessage(
        EventId = 1302,
        Level = LogLevel.Error,
        Message = "The stored Rebase credential could not be decrypted. The key ring that wrote it "
            + "is gone, so the user has to supply the token again.")]
    private static partial void LogUndecryptable(ILogger logger);

    [LoggerMessage(
        EventId = 1303,
        Level = LogLevel.Error,
        Message = "The stored Rebase credential decrypted to a value that is no longer a valid token.")]
    private static partial void LogUnusableToken(ILogger logger);
}
