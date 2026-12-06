using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Auditing;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Stages audit entries as rows belonging to the user who caused them, to be written by whatever
/// unit of work the caller is already committing.
/// </summary>
internal sealed class AuditTrail : IAuditTrail
{
    private readonly AppDbContext _context;
    private readonly IRequestOrigin _origin;
    private readonly TimeProvider _timeProvider;

    public AuditTrail(AppDbContext context, IRequestOrigin origin, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _origin = origin;
        _timeProvider = timeProvider;
    }

    public void Record(AuditAction action, string? targetId)
    {
        // Taken from the context, so this and the global query filter cannot disagree about who
        // the caller is. There is no anonymous audit entry: an action nobody owns is not one of
        // the actions this trail exists to record.
        var owner = _context.CurrentUserId
            ?? throw new InvalidOperationException(
                "An action cannot be audited without an authenticated user.");

        _context.AuditLogs.Add(AuditLog.Record(
            owner,
            action,
            targetId,
            _origin.ClientAddress,
            _timeProvider.GetUtcNow()));
    }
}
