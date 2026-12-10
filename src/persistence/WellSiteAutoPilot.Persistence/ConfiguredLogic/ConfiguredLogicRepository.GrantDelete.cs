using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Domain.ConfiguredLogic;

namespace WellSiteAutoPilot.Persistence.ConfiguredLogic;

public sealed partial class ConfiguredLogicRepository
{
    public Task DeleteRevisionAuthorizedAsync(ConfiguredLogicRevision draftRevision, AccessSubject subject,
        SecurityActorContext actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftRevision);
        if (draftRevision.Id == Guid.Empty || draftRevision.ConfiguredLogicId == Guid.Empty ||
            draftRevision.Status != ConfiguredLogicRevisionStatus.Draft) throw Conflict();
        return WriteConfigurationAuthorizedAsync(subject, actor, async () =>
        {
            var definition = await LockConfigurationAsync(draftRevision.ConfiguredLogicId, cancellationToken);
            var targets = definition.Revisions.SelectMany(DraftAssets).Distinct().Order().ToArray();
            await RequireConfigurationAssetsAsync(subject, targets, cancellationToken);
            var current = definition.Revisions.SingleOrDefault(item => item.Id == draftRevision.Id);
            if (current is null || RevisionSnapshot(current) != RevisionSnapshot(draftRevision)) throw Conflict();

            var now = (clock ?? TimeProvider.System).GetUtcNow();
            // Retained source-change findings reference revisions directly (Restrict) and
            // are not cascade-deleted with the revision. Clear them before the delete.
            await dbContext.SourceChangeImpacts.Where(item => item.RevisionId == current.Id)
                .ExecuteDeleteAsync(cancellationToken);

            if (definition.Revisions.Count == 1)
            {
                // A Configured Logic definition requires at least one revision. Deleting
                // its only (never-activated) Draft removes the whole definition; revisions
                // and bindings cascade at the database level.
                var removedDefinition = await dbContext.ConfiguredLogicDefinitions
                    .Where(item => item.Id == definition.Id).ExecuteDeleteAsync(cancellationToken);
                if (removedDefinition != 1) throw Conflict();
            }
            else
            {
                var removedRevision = await dbContext.ConfiguredLogicRevisions
                    .Where(item => item.Id == current.Id && item.Status == nameof(ConfiguredLogicRevisionStatus.Draft))
                    .ExecuteDeleteAsync(cancellationToken);
                if (removedRevision != 1) throw Conflict();
            }

            Audit(current, "CONFIGURED_LOGIC_REVISION_DELETED", actor, now);
        }, cancellationToken);
    }
}
