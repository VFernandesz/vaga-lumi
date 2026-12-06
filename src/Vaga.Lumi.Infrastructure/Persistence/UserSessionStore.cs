using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Keeps login sessions in PostgreSQL, with the payload encrypted.
/// </summary>
internal sealed class UserSessionStore : IUserSessionStore
{
    /// <summary>
    /// Its own purpose, separate from the provider tokens', so neither payload can be decrypted as
    /// the other even though both use the same key ring.
    /// </summary>
    private const string Purpose = "Vaga.Lumi.UserSession.Ticket.dp.v1";

    /// <summary>
    /// 32 bytes, so the key is not guessable and not enumerable. This is what stands in for the
    /// per-user query filter that this table cannot have: reaching a row means already holding its
    /// key. Base64url, because the value ends up inside a cookie.
    /// </summary>
    private const int KeyBytes = 32;

    private readonly AppDbContext _context;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _timeProvider;

    public UserSessionStore(
        AppDbContext context,
        IDataProtectionProvider protectionProvider,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(protectionProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _protector = protectionProvider.CreateProtector(Purpose);
        _timeProvider = timeProvider;
    }

    public async Task<string> CreateAsync(
        Guid userId,
        byte[] payload,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var key = NewKey();
        var now = _timeProvider.GetUtcNow();

        _context.UserSessions.Add(UserSession.Start(
            key,
            userId,
            Protect(payload),
            now,
            expiresAt));

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return key;
    }

    public async Task<byte[]?> FindAsync(string key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var session = await FindForReadAsync(key, cancellationToken).ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        // Checked here and not only by the cleanup job. A job that fails to run, or runs late, must
        // not leave an expired session authenticating requests.
        if (session.HasExpiredAt(_timeProvider.GetUtcNow()))
        {
            return null;
        }

        return Unprotect(session.ProtectedTicket);
    }

    public async Task RenewAsync(
        string key,
        byte[] payload,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var session = await FindForUpdateAsync(key, cancellationToken).ConfigureAwait(false);

        // No upsert. A renewal for a session that was signed out must not bring it back: the cookie
        // middleware renews on a schedule, and recreating the row here would undo every logout that
        // happened while a copied cookie was still in flight.
        if (session is null)
        {
            return;
        }

        session.Renew(Protect(payload), _timeProvider.GetUtcNow(), expiresAt);

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        await _context.UserSessions
            .Where(session => session.Id == key)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task RemoveAllForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        await _context.UserSessions
            .Where(session => session.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> RemoveExpiredAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();

        return await _context.UserSessions
            .Where(session => session.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static string NewKey() =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyBytes));

    /// <summary>
    /// Reads without tracking, because the caller receives decrypted bytes rather than an entity.
    /// Tracking would not only be useless here, it would be wrong: a tracked query resolves the row
    /// it reads against what the context already loaded, so a lookup on the authentication path
    /// could answer with a ticket the database no longer holds. Today's adapter opens a scope per
    /// call and would hide that, which is exactly why the store should not depend on it.
    /// </summary>
    private Task<UserSession?> FindForReadAsync(string key, CancellationToken cancellationToken) =>
        _context.UserSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(session => session.Id == key, cancellationToken);

    /// <summary>
    /// Tracked, unlike <see cref="FindForReadAsync"/>: the caller is about to change the row and
    /// save it.
    /// </summary>
    private Task<UserSession?> FindForUpdateAsync(string key, CancellationToken cancellationToken) =>
        _context.UserSessions.SingleOrDefaultAsync(
            session => session.Id == key,
            cancellationToken);

    private string Protect(byte[] payload) =>
        Convert.ToBase64String(_protector.Protect(payload));

    /// <summary>
    /// Returns <see langword="null"/> when the stored payload cannot be read: a revoked key, an
    /// altered row, something written under another purpose. A failure here must leave the request
    /// anonymous, never partially authenticated, so there is no path that returns salvaged bytes.
    /// </summary>
    private byte[]? Unprotect(string protectedPayload)
    {
        try
        {
            return _protector.Unprotect(Convert.FromBase64String(protectedPayload));
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
