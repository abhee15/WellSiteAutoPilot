using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace WellSiteAutoPilot.Persistence.Connections;

/// <summary>
/// Repeats a serializable write that locks a Connection row when another session committed to that row first.
/// The connection monitor and manual connection tests write a Connection's test fields on their own schedule, so a user's
/// write that read before such a commit meets a serialization failure when it locks the row. The attempt must rebuild all of
/// its state inside the transaction and reach no system outside the database, because it may run again.
/// </summary>
internal static class ConnectionRowWrites
{
    public const int MaximumAttempts = 3;

    public static async Task<T> RetryAsync<T>(DbContext db, Func<Task<T>> attempt)
    {
        for (var number = 1; ; number++)
        {
            try
            {
                return await attempt();
            }
            catch (Exception error) when (number < MaximumAttempts && IsSerializationConflict(error))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public static Task RetryAsync(DbContext db, Func<Task> attempt) => RetryAsync(db, async () =>
    {
        await attempt();
        return true;
    });

    public static bool IsSerializationConflict(Exception error) => error.GetBaseException() is PostgresException
        { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected };
}
