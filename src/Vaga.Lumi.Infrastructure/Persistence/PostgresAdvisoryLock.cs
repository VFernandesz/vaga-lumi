using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The named locks, as PostgreSQL session-level advisory locks.
/// </summary>
/// <remarks>
/// <para>
/// No table, no row, no expiry to tune. The lock belongs to the connection that took it, so a
/// container that is killed mid-round loses its session and the lock goes with it — which is the
/// property a lock row cannot offer without a lease, a clock and a story about what happens when
/// the lease expires while the work is still running.
/// </para>
/// <para>
/// Its own connection, for the same reason: the lock lives as long as the session does. Borrowing
/// the <see cref="AppDbContext"/>'s connection would tie the lock's lifetime to whatever the
/// context decides to do with it between queries, and the context is scoped per user inside the
/// round the lock is protecting.
/// </para>
/// </remarks>
internal sealed partial class PostgresAdvisoryLock : ISyncLock
{
    /// <summary>
    /// A lock's identity. Advisory locks share one namespace per database, so the number has to be
    /// distinctive rather than small: the bytes spell <c>VALUMI</c> followed by the lock's own
    /// number, which is what leaves room for more than one of them without a collision.
    /// </summary>
    /// <remarks>
    /// Derived from the enum's value, so adding a lock is adding a member. The mapping is checked
    /// rather than assumed: an unknown member would otherwise produce a key of its own and two
    /// callers would silently hold what they both believe is the same lock.
    /// </remarks>
    private static long KeyOf(SyncLockName name) => name switch
    {
        SyncLockName.Catalog => 0x5641_4C55_4D49_0001,
        SyncLockName.InterestDelivery => 0x5641_4C55_4D49_0002,
        SyncLockName.Tailoring => 0x5641_4C55_4D49_0003,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown lock."),
    };

    private readonly string _connectionString;
    private readonly ILogger<PostgresAdvisoryLock> _logger;

    public PostgresAdvisoryLock(string connectionString, ILogger<PostgresAdvisoryLock> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(logger);

        _connectionString = connectionString;
        _logger = logger;
    }

    public async Task<IAsyncDisposable?> TryAcquireAsync(
        SyncLockName name,
        CancellationToken cancellationToken)
    {
        var key = KeyOf(name);
        var connection = new NpgsqlConnection(_connectionString);

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = Command(connection, "SELECT pg_try_advisory_lock($1)", key);
            var acquired = await command
                .ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false) as bool?;

            if (acquired is not true)
            {
                await connection.DisposeAsync().ConfigureAwait(false);

                return null;
            }

            return new Handle(connection, key, _logger);
        }
        catch
        {
            // Nothing was handed back, so nothing else can close this connection.
            await connection.DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, long key)
    {
        var command = new NpgsqlCommand(sql, connection);

        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Bigint,
            Value = key,
        });

        return command;
    }

    private sealed partial class Handle : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly long _key;
        private readonly ILogger<PostgresAdvisoryLock> _logger;

        public Handle(NpgsqlConnection connection, long key, ILogger<PostgresAdvisoryLock> logger)
        {
            _connection = connection;
            _key = key;
            _logger = logger;
        }

        /// <summary>
        /// Releases the lock and closes the session.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Unlocked explicitly, even though closing the session would release it anyway and Npgsql
        /// sends <c>DISCARD ALL</c> when a pooled connection is returned. Depending on that would
        /// make correctness here a property of the pool's reset behaviour, which is a setting.
        /// </para>
        /// <para>
        /// And it never throws. This runs in the <c>await using</c> that wraps a whole round, so an
        /// exception escaping here would replace the round's own failure with a lock error — hiding
        /// the thing worth reading. A failure to unlock is not even a leak: the lock dies with the
        /// session being closed on the next line.
        /// </para>
        /// </remarks>
        public async ValueTask DisposeAsync()
        {
            try
            {
                // CancellationToken.None: the round being cancelled is the usual reason to get here.
                await using var command = Command(
                    _connection,
                    "SELECT pg_advisory_unlock($1)",
                    _key);
                await command.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
            {
                LogUnlockFailed(_logger, exception);
            }
            finally
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        [LoggerMessage(
            Level = LogLevel.Debug,
            Message = "Releasing the sync lock failed; closing the session releases it.")]
        private static partial void LogUnlockFailed(ILogger logger, Exception exception);
    }
}
