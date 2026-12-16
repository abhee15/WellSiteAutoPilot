using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WellSiteAutoPilot.Application.Connections;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Failures;
using WellSiteAutoPilot.Persistence.Audit;
using WellSiteAutoPilot.Persistence.Security;

namespace WellSiteAutoPilot.Persistence.Connections;

public sealed class ConnectionRepository(WellSiteAutoPilotDbContext dbContext, TimeProvider? clock = null) : IConnectionRepository
{
    private const string NameIndex = "IX_connections_NormalizedName";
    private TimeProvider Time => clock ?? TimeProvider.System;

    public async Task<IReadOnlyList<ConnectionRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        var entities = await dbContext.Connections.AsNoTracking().OrderBy(item => item.NormalizedName).ToArrayAsync(cancellationToken);
        // The same test the update and delete guards use: any source binding means Assets were imported.
        var withImports = (await dbContext.Connections.AsNoTracking()
            .Where(item => dbContext.SourceBindings.Any(binding => binding.ConnectionId == item.Id))
            .Select(item => item.Id).ToArrayAsync(cancellationToken)).ToHashSet();
        return entities.Select(entity => ToRecord(entity, withImports.Contains(entity.Id))).ToArray();
    }

    public async Task<ConnectionRecord?> FindAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await dbContext.Connections.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return entity is null ? null : ToRecord(entity, await HasImportsAsync(id, cancellationToken));
    }

    public Task CreateAuthorizedAsync(ConnectionRecord connection, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return WriteAsync(subject, actor, () =>
        {
            dbContext.Connections.Add(new ConnectionEntity
            {
                Id = connection.Id, Name = connection.Name, NormalizedName = Normalize(connection.Name),
                AdapterKey = connection.AdapterKey, SettingsVersion = connection.SettingsVersion,
                SettingsJson = JsonSerializer.Serialize(connection.Settings), IsEnabled = connection.IsEnabled,
                Revision = 1, CreatedAtUtc = connection.CreatedAtUtc, UpdatedAtUtc = connection.CreatedAtUtc
            });
            Audit("connection.created", connection.Id, subject, actor,
                new { connection.AdapterKey, SettingNames = connection.Settings.Keys.Order(StringComparer.Ordinal) });
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<ConnectionRecord> UpdateAuthorizedAsync(Guid id, int expectedRevision, string name, int settingsVersion,
        IReadOnlyDictionary<string, string> settings, IReadOnlyCollection<string> sourceSettingKeys, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(sourceSettingKeys);
        await WriteAsync(subject, actor, async () =>
        {
            var entity = await LockAsync(id, expectedRevision, cancellationToken);
            var before = JsonSerializer.Deserialize<Dictionary<string, string>>(entity.SettingsJson) ?? [];
            var moved = sourceSettingKeys.Any(key =>
                !string.Equals(before.GetValueOrDefault(key), settings.GetValueOrDefault(key), StringComparison.Ordinal));
            if (moved && await dbContext.SourceBindings.AnyAsync(binding => binding.ConnectionId == id, cancellationToken))
                throw new WellSiteAutoPilotException(ConnectionFailureCodes.SourceLocked, FailureKind.Conflict,
                    "Assets were imported from this connection, so it cannot be pointed at a different system. " +
                    "Create a new connection for the other system instead.");
            entity.Name = name;
            entity.NormalizedName = Normalize(name);
            entity.SettingsVersion = settingsVersion;
            entity.SettingsJson = JsonSerializer.Serialize(settings);
            Touch(entity);
            Audit("connection.updated", id, subject, actor, new { entity.AdapterKey, SettingNames = settings.Keys.Order(StringComparer.Ordinal) });
        }, cancellationToken);
        return await ReloadRecord(id, cancellationToken);
    }

    public async Task<ConnectionRecord> SetEnabledAuthorizedAsync(Guid id, int expectedRevision, bool enabled,
        AccessSubject subject, SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        await WriteAsync(subject, actor, async () =>
        {
            var entity = await LockAsync(id, expectedRevision, cancellationToken);
            if (entity.IsEnabled == enabled) return;
            entity.IsEnabled = enabled;
            Touch(entity);
            Audit(enabled ? "connection.enabled" : "connection.disabled", id, subject, actor, new { entity.AdapterKey });
        }, cancellationToken);
        return await ReloadRecord(id, cancellationToken);
    }

    public async Task<ConnectionRecord> RecordTestAuthorizedAsync(Guid id, ConnectionTestRecord result,
        Func<int, TimeSpan> delayAfter, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(delayAfter);
        await WriteAsync(subject, actor, async () =>
        {
            var entity = await LockAsync(id, null, cancellationToken);
            // A test of settings that have since changed says nothing about the current ones.
            if (entity.Revision != result.TestedRevision) return;
            entity.LastTestOutcome = result.Outcome;
            entity.LastTestMessage = result.Message;
            entity.LastTestActingAs = result.ActingAs;
            entity.LastTestAtUtc = result.TestedAtUtc;
            entity.LastTestRevision = result.TestedRevision;
            entity.LastTestSource = result.Source;
            if (result.Outcome == WellSiteAutoPilot.Integration.Contracts.Providers.AdapterTestOutcomes.Healthy)
            {
                // A working test always counts at once and starts the monitor's back-off over.
                entity.ConsecutiveFailureCount = 0;
                entity.NextCheckAtUtc = null;
            }
            else
            {
                // A failing manual test must not re-arm the automatic monitor to retry within seconds: that silently
                // doubles the sign-in attempts the outside system sees for every manual click, which is what can lock
                // a Windows account out. The scheduled check still runs, but only after the same back-off a failing
                // scheduled check would already wait out.
                entity.ConsecutiveFailureCount++;
                entity.NextCheckAtUtc = result.TestedAtUtc + delayAfter(entity.ConsecutiveFailureCount);
            }
            Audit("connection.tested", id, subject, actor, new { entity.AdapterKey, result.Outcome });
        }, cancellationToken);
        return await ReloadRecord(id, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ClaimDueChecksAsync(DateTimeOffset now, TimeSpan lease, int limit,
        CancellationToken cancellationToken = default)
    {
        // Read committed with SKIP LOCKED: two Server instances sweeping together each take different connections.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var due = await dbContext.Connections.FromSqlInterpolated($"""
            SELECT c.* FROM integration.connections AS c
            WHERE c."IsEnabled" AND (c."NextCheckAtUtc" IS NULL OR c."NextCheckAtUtc" <= {now})
            ORDER BY c."NextCheckAtUtc" NULLS FIRST, c."Id"
            LIMIT {limit} FOR UPDATE OF c SKIP LOCKED
            """).ToArrayAsync(cancellationToken);
        foreach (var entity in due) entity.NextCheckAtUtc = now + lease;
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
        return due.Select(entity => entity.Id).ToArray();
    }

    public async Task<ScheduledCheckOutcome> RecordScheduledCheckAsync(Guid id, ConnectionTestRecord result,
        Func<int, TimeSpan> delayAfter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(delayAfter);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var entity = (await dbContext.Connections.FromSqlInterpolated($"""
            SELECT c.* FROM integration.connections AS c WHERE c."Id" = {id} FOR UPDATE OF c
            """).ToArrayAsync(cancellationToken)).SingleOrDefault();
        // Deleted, disabled or edited while the check ran: what it found no longer describes this connection.
        if (entity is null || !entity.IsEnabled || entity.Revision != result.TestedRevision)
        {
            dbContext.ChangeTracker.Clear();
            return new ScheduledCheckOutcome(false, false);
        }
        var outcomeChanged = entity.LastTestOutcome != result.Outcome || entity.LastTestRevision != result.TestedRevision;
        var visibleChange = outcomeChanged || entity.LastTestMessage != result.Message;
        var previous = entity.LastTestOutcome;
        entity.ConsecutiveFailureCount = result.Outcome == WellSiteAutoPilot.Integration.Contracts.Providers.AdapterTestOutcomes.Healthy
            ? 0 : entity.ConsecutiveFailureCount + 1;
        entity.LastTestOutcome = result.Outcome;
        entity.LastTestMessage = result.Message;
        entity.LastTestActingAs = result.ActingAs;
        entity.LastTestAtUtc = result.TestedAtUtc;
        entity.LastTestRevision = result.TestedRevision;
        entity.LastTestSource = result.Source;
        entity.NextCheckAtUtc = result.TestedAtUtc + delayAfter(entity.ConsecutiveFailureCount);
        if (outcomeChanged)
            dbContext.AuditEvents.Add(new AuditEventEntity
            {
                Id = Guid.NewGuid(), OccurredAtUtc = Time.GetUtcNow(), ActorUserId = null,
                ActorIdentity = ConnectionMonitorActor.Identity, CorrelationId = null, Action = "connection.status_changed",
                TargetType = "connection", TargetId = id.ToString(), AssetId = null,
                DetailsJson = JsonSerializer.Serialize(new { entity.AdapterKey, From = previous, To = result.Outcome })
            });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
        return new ScheduledCheckOutcome(true, visibleChange);
    }

    public Task RecordDiscoveryAuthorizedAsync(Guid id, int found, int warnings, bool complete, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default) =>
        WriteAsync(subject, actor, async () =>
        {
            var entity = await LockAsync(id, null, cancellationToken);
            Audit("connection.discovered", id, subject, actor, new { entity.AdapterKey, Found = found, Warnings = warnings, Complete = complete });
        }, cancellationToken);

    public Task DeleteAuthorizedAsync(Guid id, AccessSubject subject, SecurityActorContext actor,
        CancellationToken cancellationToken = default) =>
        WriteAsync(subject, actor, async () =>
        {
            var entity = await LockAsync(id, null, cancellationToken);
            if (await dbContext.SourceBindings.AnyAsync(binding => binding.ConnectionId == id, cancellationToken) ||
                await dbContext.Assets.AnyAsync(asset => asset.OwnerConnectionId == id, cancellationToken) ||
                await dbContext.AssetViews.AnyAsync(view => view.ConnectionId == id, cancellationToken) ||
                await dbContext.SourceChecks.AnyAsync(check => check.ConnectionId == id, cancellationToken) ||
                await dbContext.ConnectionCommandCatalogs.AnyAsync(catalog => catalog.ConnectionId == id, cancellationToken))
                throw new WellSiteAutoPilotException(ConnectionFailureCodes.HasImports, FailureKind.Conflict,
                    "This Connection has imported Assets, Views, source-check history or a command catalog, so it cannot be deleted. Disable it instead.");
            dbContext.Connections.Remove(entity);
            Audit("connection.deleted", id, subject, actor, new { entity.AdapterKey });
        }, cancellationToken);

    private async Task<ConnectionEntity> Reload(Guid id, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        return await dbContext.Connections.AsNoTracking().SingleAsync(item => item.Id == id, cancellationToken);
    }

    private async Task<ConnectionRecord> ReloadRecord(Guid id, CancellationToken cancellationToken) =>
        ToRecord(await Reload(id, cancellationToken), await HasImportsAsync(id, cancellationToken));

    private Task<bool> HasImportsAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.SourceBindings.AsNoTracking().AnyAsync(binding => binding.ConnectionId == id, cancellationToken);

    private async Task<ConnectionEntity> LockAsync(Guid id, int? expectedRevision, CancellationToken cancellationToken)
    {
        var entity = (await dbContext.Connections.FromSqlInterpolated($"""
            SELECT c.* FROM integration.connections AS c WHERE c."Id" = {id} FOR UPDATE OF c
            """).ToArrayAsync(cancellationToken)).SingleOrDefault()
            ?? throw new WellSiteAutoPilotException(ConnectionFailureCodes.NotFound, FailureKind.NotFound,
                "The connection was not found.");
        if (expectedRevision is { } expected && expected != entity.Revision)
            throw new WellSiteAutoPilotException(ConnectionFailureCodes.StaleRevision, FailureKind.Conflict,
                "The connection was changed by someone else. Reload it and try again.");
        return entity;
    }

    private void Touch(ConnectionEntity entity)
    {
        entity.Revision++;
        entity.UpdatedAtUtc = Time.GetUtcNow();
    }

    private async Task WriteAsync(AccessSubject subject, SecurityActorContext actor, Func<Task> stage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.UserId != subject.UserId || string.IsNullOrWhiteSpace(actor.IdentityName) || actor.IdentityName.Length > 256)
            throw new WellSiteAutoPilotException("SECURITY_REQUEST_SUBJECT_INVALID", FailureKind.Authorization,
                "A bound authenticated actor is required.");
        // Serializable writes can lose a race with the connection monitor's row locks; every stage rebuilds its state, so it is safe to rerun.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                await GrantWriteGuard.RequireDeploymentAsync(dbContext, subject, WellSitePermissions.ConnectionsManage, Time,
                    cancellationToken);
                await stage();
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            catch (Exception exception) when (exception.GetBaseException() is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: NameIndex })
            {
                dbContext.ChangeTracker.Clear();
                throw new WellSiteAutoPilotException(ConnectionFailureCodes.NameConflict, FailureKind.Conflict,
                    "Another connection already has that name.", innerException: exception);
            }
            catch (Exception exception) when (IsSerializationConflict(exception) && attempt < MaximumWriteAttempts)
            {
                dbContext.ChangeTracker.Clear();
            }
            catch (Exception exception) when (IsSerializationConflict(exception))
            {
                dbContext.ChangeTracker.Clear();
                throw new WellSiteAutoPilotException("SECURITY_ACCESS_CONFLICT", FailureKind.Conflict,
                    "Access or the connection changed concurrently. Reload before retrying.", innerException: exception);
            }
        }
    }

    private const int MaximumWriteAttempts = 3;

    private static bool IsSerializationConflict(Exception exception) => exception.GetBaseException() is PostgresException postgres &&
        postgres.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected;

    private void Audit(string action, Guid id, AccessSubject subject, SecurityActorContext actor, object details) =>
        dbContext.AuditEvents.Add(new AuditEventEntity
        {
            Id = Guid.NewGuid(), OccurredAtUtc = Time.GetUtcNow(), ActorUserId = subject.UserId,
            ActorIdentity = actor.IdentityName.Trim(), CorrelationId = actor.CorrelationId, Action = action,
            TargetType = "connection", TargetId = id.ToString(), AssetId = null, DetailsJson = JsonSerializer.Serialize(details)
        });

    private static string Normalize(string name) => name.Trim().ToUpperInvariant();

    private static ConnectionRecord ToRecord(ConnectionEntity entity, bool hasImports) => new(entity.Id, entity.Name, entity.AdapterKey,
        entity.SettingsVersion, JsonSerializer.Deserialize<Dictionary<string, string>>(entity.SettingsJson) ?? [],
        entity.IsEnabled, entity.Revision, entity.CreatedAtUtc, entity.UpdatedAtUtc,
        entity.LastTestOutcome is null || entity.LastTestAtUtc is null || entity.LastTestRevision is null
            ? null
            : new ConnectionTestRecord(entity.LastTestOutcome, entity.LastTestMessage ?? string.Empty,
                entity.LastTestActingAs, entity.LastTestAtUtc.Value, entity.LastTestRevision.Value,
                entity.LastTestSource ?? ConnectionTestSources.Manual),
        hasImports);
}
