using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace WellSiteAutoPilot.Persistence;

/// <summary>
/// Runs one write as a SERIALIZABLE transaction and runs it again when PostgreSQL could not serialize it.
/// <para>
/// PostgreSQL's serializable isolation is optimistic: when transactions that read and write overlapping rows, pages or
/// whole small tables run at the same time, it aborts one of them with a serialization failure (40001), and a deadlock
/// (40P01) ends the same way. Neither means the data was in conflict: PostgreSQL documents that an application using this
/// level must retry such a transaction, since a retry sees the other transaction's committed result and either succeeds or
/// fails on the real business check. Background work (connection checks, the scheduler, the worker's execution updates)
/// writes to tables a configuration write reads, so without the retry a user's save failed at random as "changed
/// concurrently".
/// </para>
/// <para>
/// The write is the whole unit: its checks, reads and changes run again from the start in a new transaction, after the
/// failed attempt's tracked changes are dropped. Only a failure PostgreSQL itself calls retryable is retried, a bounded
/// number of times; a business conflict or a unique violation surfaces on the first attempt, and the last retryable failure
/// surfaces unchanged for the caller to report.
/// </para>
/// </summary>
public static class SerializableWrite
{
    /// <summary>The attempts a write gets before its last serialization failure is reported.</summary>
    public const int MaximumAttempts = 4;

    /// <summary>
    /// Runs <paramref name="write"/> in a serializable transaction, saves the context's changes and commits; on a
    /// serialization failure or deadlock, drops the context's tracked changes and runs it again, up to
    /// <see cref="MaximumAttempts"/> times. Returns the attempt that committed.
    /// </summary>
    public static async Task<int> RunAsync(DbContext context, Func<Task> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(write);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                await write();
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return attempt;
            }
            catch (Exception exception) when (attempt < MaximumAttempts && IsRetryable(exception))
            {
                // The transaction was rolled back when it was disposed; what the attempt added to the context goes with it.
                context.ChangeTracker.Clear();
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt * attempt), cancellationToken);
            }
        }
    }

    /// <summary>True for a failure that rerunning the whole transaction can clear: a serialization failure or a deadlock.</summary>
    public static bool IsRetryable(Exception exception) =>
        exception?.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
        };
}
