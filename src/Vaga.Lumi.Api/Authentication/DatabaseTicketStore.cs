using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Api.Authentication;

/// <summary>
/// Keeps authentication tickets on the server, so the cookie carries only a session key.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes signing out take effect for whoever holds a copy of the cookie. Without a
/// ticket store the cookie *is* the session, and <c>SignOutAsync</c> only asks the browser to drop
/// it.
/// </para>
/// <para>
/// Registered as a singleton because <see cref="CookieAuthenticationOptions.SessionStore"/> is set
/// once, so each call opens its own scope to reach the scoped <see cref="IUserSessionStore"/> and
/// its <c>DbContext</c>. Holding a scoped service in a singleton would capture one
/// <c>DbContext</c> for the life of the process.
/// </para>
/// </remarks>
internal sealed class DatabaseTicketStore : ITicketStore
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _fallbackLifetime;

    public DatabaseTicketStore(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        TimeSpan fallbackLifetime)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _fallbackLifetime = fallbackLifetime;
    }

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);

        var userId = UserIdFrom(ticket);

        return await WithStoreAsync(store => store.CreateAsync(
            userId,
            Serialize(ticket),
            ExpiryOf(ticket),
            CancellationToken.None)).ConfigureAwait(false);
    }

    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);

        await WithStoreAsync(store => store.RenewAsync(
            key,
            Serialize(ticket),
            ExpiryOf(ticket),
            CancellationToken.None)).ConfigureAwait(false);
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        var payload = await WithStoreAsync(store =>
            store.FindAsync(key, CancellationToken.None)).ConfigureAwait(false);

        if (payload is null)
        {
            return null;
        }

        // A payload that will not deserialize leaves the request anonymous. The store already
        // returns null for anything it cannot decrypt; this covers a ticket written by an older
        // serializer format.
        try
        {
            return TicketSerializer.Default.Deserialize(payload);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public Task RemoveAsync(string key) =>
        WithStoreAsync(store => store.RemoveAsync(key, CancellationToken.None));

    private static byte[] Serialize(AuthenticationTicket ticket) =>
        TicketSerializer.Default.Serialize(ticket);

    /// <summary>
    /// The owner of the session, taken from the ticket the sign-in built.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When the ticket carries no usable local user id. Throwing refuses the sign-in: a session row
    /// with no real owner could not be revoked by user and would outlive account deletion, since
    /// the foreign key is what cascades.
    /// </exception>
    private static Guid UserIdFrom(AuthenticationTicket ticket)
    {
        var subject = ticket.Principal.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(subject, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException(
                "The authentication ticket carries no local user id, so no session can be stored.");
    }

    private DateTimeOffset ExpiryOf(AuthenticationTicket ticket) =>
        ticket.Properties.ExpiresUtc ?? _timeProvider.GetUtcNow().Add(_fallbackLifetime);

    private async Task<T> WithStoreAsync<T>(Func<IUserSessionStore, Task<T>> work)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();

        return await work(scope.ServiceProvider.GetRequiredService<IUserSessionStore>())
            .ConfigureAwait(false);
    }

    private async Task WithStoreAsync(Func<IUserSessionStore, Task> work)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();

        await work(scope.ServiceProvider.GetRequiredService<IUserSessionStore>())
            .ConfigureAwait(false);
    }
}
