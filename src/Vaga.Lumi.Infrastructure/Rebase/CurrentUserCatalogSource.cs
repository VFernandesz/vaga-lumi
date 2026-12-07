using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Reads the catalogue with the current user's stored credential.
/// </summary>
/// <remarks>
/// <para>
/// This is the only place the sync's token is decrypted, and it never leaves the method. The port
/// above it takes no token, so no use case can be handed one — which is what keeps security rule 2
/// true for a feature whose whole job is to use the token.
/// </para>
/// <para>
/// There is no user parameter either. The credential is found through the global query filter, so
/// "whose catalogue" is decided by the scope the caller established, exactly as it is for every
/// other personal read in the application. A caller that forgot finds no credential rather than
/// somebody else's.
/// </para>
/// </remarks>
internal sealed partial class CurrentUserCatalogSource : ICatalogSource
{
    private readonly AppDbContext _context;
    private readonly ProviderCredentialProtector _protector;
    private readonly IRebaseCatalog _catalog;
    private readonly ILogger<CurrentUserCatalogSource> _logger;

    public CurrentUserCatalogSource(
        AppDbContext context,
        ProviderCredentialProtector protector,
        IRebaseCatalog catalog,
        ILogger<CurrentUserCatalogSource> logger)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logger);

        _context = context;
        _protector = protector;
        _catalog = catalog;
        _logger = logger;
    }

    public async Task<RebaseCatalogResult> GetJobsAsync(
        RebaseJobQuery query,
        CancellationToken cancellationToken)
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
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.NoCredential);
        }

        var plaintext = _protector.Unprotect(CredentialProvider.Rebase, ciphertext);

        if (plaintext is null)
        {
            // A revoked or lost Data Protection key, or a tampered row. The stored value can never
            // be read again, so the only way forward is a new token from the user — the same
            // conclusion as a stored token the provider rejects.
            LogUndecryptable(_logger);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.NoCredential);
        }

        ProviderToken token;

        try
        {
            token = ProviderToken.Create(plaintext);
        }
        catch (ArgumentException)
        {
            // The value object refuses what it would not have accepted on the way in. Reaching here
            // means the row predates a rule change or was written by something else. The exception
            // is not logged: its message quotes the rule, and its data is the token.
            LogUnusableToken(_logger);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.NoCredential);
        }

        return await _catalog
            .GetJobsAsync(token, query, cancellationToken)
            .ConfigureAwait(false);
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
