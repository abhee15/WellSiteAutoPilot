using Microsoft.EntityFrameworkCore;
using Npgsql;
using WellSiteAutoPilot.Persistence;

/// <summary>
/// <see cref="SerializableWrite"/> against a real PostgreSQL: a write that another committed transaction made
/// unserializable runs again and commits; a duplicate is not retried; and a write that can never be serialized reports
/// its last serialization failure after the bounded attempts. The interference is deterministic: a second connection
/// changes the row between the write's first read and its update, which PostgreSQL refuses with 40001.
/// </summary>
internal static class SerializableWriteChecks
{
    public static async Task RunAsync(DbContextOptions<WellSiteAutoPilotDbContext> options, string connectionString)
    {
        await using (var setup = new WellSiteAutoPilotDbContext(options))
            await setup.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS public.serializable_write_check (id uuid PRIMARY KEY, value integer NOT NULL)");
        var id = Guid.NewGuid();
        try
        {
            await using var context = new WellSiteAutoPilotDbContext(options);
            await context.Database.ExecuteSqlAsync($"INSERT INTO public.serializable_write_check (id, value) VALUES ({id}, 0)");

            // Interfered with once: the second attempt sees the other transaction's +100 and adds its own +1.
            var runs = 0;
            var committed = await SerializableWrite.RunAsync(context, async () =>
            {
                runs++;
                await context.Database.ExecuteSqlAsync($"SELECT value FROM public.serializable_write_check WHERE id = {id}");
                if (runs == 1) await BumpElsewhereAsync(connectionString, id);
                await context.Database.ExecuteSqlAsync($"UPDATE public.serializable_write_check SET value = value + 1 WHERE id = {id}");
            });
            Expect(committed == 2 && runs == 2, $"A write made unserializable once commits on its second attempt (took {committed}).");
            Expect(await ValueAsync(context, id) == 101, "The retried write saw the other transaction's change and applied its own once.");

            // A duplicate is a real conflict: it surfaces on the first attempt.
            runs = 0;
            try
            {
                await SerializableWrite.RunAsync(context, async () =>
                {
                    runs++;
                    await context.Database.ExecuteSqlAsync($"INSERT INTO public.serializable_write_check (id, value) VALUES ({id}, 1)");
                });
                throw new InvalidOperationException("A duplicate key was written.");
            }
            catch (PostgresException failure) when (failure.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                Expect(runs == 1 && !SerializableWrite.IsRetryable(failure), "A unique violation is not retried.");
            }

            // Interfered with every time: the last serialization failure is reported after the bounded attempts.
            runs = 0;
            try
            {
                await SerializableWrite.RunAsync(context, async () =>
                {
                    runs++;
                    await context.Database.ExecuteSqlAsync($"SELECT value FROM public.serializable_write_check WHERE id = {id}");
                    await BumpElsewhereAsync(connectionString, id);
                    await context.Database.ExecuteSqlAsync($"UPDATE public.serializable_write_check SET value = value + 1 WHERE id = {id}");
                });
                throw new InvalidOperationException("A write that can never be serialized committed.");
            }
            catch (Exception failure) when (SerializableWrite.IsRetryable(failure))
            {
                Expect(runs == SerializableWrite.MaximumAttempts, $"A write is attempted {SerializableWrite.MaximumAttempts} times, not {runs}.");
            }
            Expect(await ValueAsync(context, id) == 101 + 100 * SerializableWrite.MaximumAttempts,
                "No failed attempt left its own change behind.");
        }
        finally
        {
            await using var cleanup = new WellSiteAutoPilotDbContext(options);
            // The scratch table is not part of the schema, so nothing after this check sees it.
            await cleanup.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS public.serializable_write_check");
        }

        Console.WriteLine("Serializable writes retry serialization failures, and only those, a bounded number of times.");
    }

    private static async Task BumpElsewhereAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE public.serializable_write_check SET value = value + 100 WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ValueAsync(WellSiteAutoPilotDbContext context, Guid id) =>
        await context.Database.SqlQuery<int>($"SELECT value AS \"Value\" FROM public.serializable_write_check WHERE id = {id}").SingleAsync();

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
