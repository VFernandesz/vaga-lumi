using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The sync lock, as a PostgreSQL session-level advisory lock.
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
    /// The lock's identity. Advisory locks share one namespace per database, so the number has to
    /// be distinctive rather than small: the bytes spell <c>VALUMI</c> followed by the lock's own
    /// number, which leaves room for a second lock later without a collision.
    /// </summary>
    private const long CatalogSyncKey = 0x5641_4C55_4D49_0001;

    private readonly string _connectionString;
    private readonly ILogger<PostgresAdvisoryLock> _logger;

    public PostgresAdvisoryLock(string connectionString, ILogger<PostgresAdvisoryLock> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(logger);

        _connectionString = connectionString;
        _logger = logger;
    }

    public async Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(_connectionString);

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = Command(connection, "SELECT pg_try_advisory_lock($1)");
            var acquired = await command
                .ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false) as bool?;

            if (acquired is not true)
            {
                await connection.DisposeAsync().ConfigureAwait(false);

                return null;
            }

            return new Handle(connection, _logger);
        }
        catch
        {
            // Nothing was handed back, so nothing else can close this connection.
            await connection.DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql)
    {
        var command = new NpgsqlCommand(sql, connection);

        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Bigint,
            Value = CatalogSyncKey,
        });

        return command;
    }

    private sealed partial class Handle : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly ILogger<PostgresAdvisoryLock> _logger;

        public Handle(NpgsqlConnection connection, ILogger<PostgresAdvisoryLock> logger)
        {
            _connection = connection;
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
                await using var command = Command(_connection, "SELECT pg_advisory_unlock($1)");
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
