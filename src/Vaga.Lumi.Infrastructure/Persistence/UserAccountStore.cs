using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence;

internal sealed class UserAccountStore : IUserAccountStore
{
    private readonly AppDbContext _context;
    private readonly TimeProvider _timeProvider;

    public UserAccountStore(AppDbContext context, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task<Guid> EnsureAsync(
        string verifiedEmail,
        string externalLoginId,
        CancellationToken cancellationToken)
    {
        var normalised = User.NormaliseEmail(verifiedEmail);

        var existing = await _context.Users
            .SingleOrDefaultAsync(user => user.Email == normalised, cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            // The stored ExternalLoginId is left as it was: it records which provider account first
            // signed in with this address, and the address is the identity. Overwriting it would
            // also collide with its unique index whenever two accounts share a verified e-mail.
            return existing.Id;
        }

        var created = User.Register(normalised, externalLoginId, _timeProvider.GetUtcNow());

        _context.Users.Add(created);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return created.Id;
    }
}
