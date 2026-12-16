using WellSiteAutoPilot.Application.Executions;
using WellSiteAutoPilot.Domain.ConfiguredLogic;
using WellSiteAutoPilot.Domain.Executions;

/// <summary>
/// Pure, DB-free checks of <see cref="ConfiguredExecutionSnapshot"/>'s one-well-module-to-View fan-out: a module
/// that declares exactly one asset role bound through a View must build one independent execution command per
/// current View member, following live membership rather than the asset set frozen at save time.
/// </summary>
internal static class ConfiguredExecutionSnapshotFanOutChecks
{
    private const string Manifest = """
        {
          "manifestVersion": 1, "moduleId": "weatherford.fanout-presentation", "version": "1.0.0",
          "displayName": "Fan-out presentation", "publisher": "Weatherford", "runtime": "DotNet",
          "executionProfile": "ScheduledOneShot", "entryPoint": "Weatherford.FanOutPresentation.EntryPoint",
          "minimumSdkVersion": "1.0.0",
          "assetRequirements": [{ "role": "well", "minimumCount": 1, "maximumCount": 1,
            "requiredAssetTypeKey": "well", "requiredTraits": [] }],
          "dataRequirements": [],
          "commandRequirements": []
        }
        """;

    public static void Run()
    {
        var configuredLogicId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var viewId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var wells = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();

        var configuredLogic = new ConfiguredLogicDefinition(configuredLogicId, "Rod pump pilot assignment",
            revisionId, DateTimeOffset.UtcNow, []);
        var revision = new ConfiguredLogicRevision(revisionId, configuredLogicId, 1,
            "weatherford.fanout-presentation", "1.0.0", Manifest, ExecutionMode.Shadow, "{}",
            ConfiguredLogicRevisionStatus.Active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            null,
            wells.Select(id => new ConfiguredLogicAssetBinding("well", id, "{}")).ToArray(),
            [],
            new ConfiguredLogicViewBinding(viewId, 2, connectionId, "well"));

        // A view with 5 members gives 5 separate commands, each tied to exactly one well.
        var commands = ConfiguredExecutionSnapshot.Create(configuredLogic, revision, ExecutionTriggerKind.Manual, null, wells);
        if (commands.Count != 5)
            throw new InvalidOperationException($"Expected 5 fan-out commands for a 5-well view, got {commands.Count}.");
        foreach (var command in commands)
        {
            if (command.Assets.Count != 1)
                throw new InvalidOperationException("Each fan-out command must carry exactly one asset.");
        }
        var commandWellIds = commands.Select(command => command.Assets.Single().AssetId).Order().ToArray();
        if (!commandWellIds.SequenceEqual(wells.Order()))
            throw new InvalidOperationException("Fan-out commands did not cover every current view member exactly once.");

        // Membership changes after assignment are picked up on the next run: removing a well from the live
        // view membership drops its command, without needing the revision itself to be re-saved.
        var remaining = wells.Take(4).ToArray();
        var afterRemoval = ConfiguredExecutionSnapshot.Create(configuredLogic, revision, ExecutionTriggerKind.Manual, null, remaining);
        if (afterRemoval.Count != 4 ||
            afterRemoval.Any(command => command.Assets.Single().AssetId == wells[4]))
            throw new InvalidOperationException("A well removed from the view's live membership still produced a command.");

        // A well added to the view since the revision was last saved has no resolved asset binding yet, so it
        // is excluded from the run and reported as pending rather than silently producing a broken command.
        var addedWell = Guid.NewGuid();
        var withAddedMember = wells.Append(addedWell).ToArray();
        var afterAddition = ConfiguredExecutionSnapshot.Create(configuredLogic, revision, ExecutionTriggerKind.Manual, null, withAddedMember);
        if (afterAddition.Count != 5 || afterAddition.Any(command => command.Assets.Single().AssetId == addedWell))
            throw new InvalidOperationException("A well added to the view's live membership was incorrectly included before being resolved.");
        var pending = ConfiguredExecutionSnapshot.GetPendingViewMembers(revision, withAddedMember);
        if (pending.Count != 1 || pending[0] != addedWell)
            throw new InvalidOperationException("GetPendingViewMembers did not report the newly added, unresolved well.");

        // A composition module (more than one declared role) keeps the original all-in-one binding: one
        // command carrying every bound asset, never a fan-out.
        const string compositionManifest = """
            {
              "manifestVersion": 1, "moduleId": "weatherford.composition-presentation", "version": "1.0.0",
              "displayName": "Composition presentation", "publisher": "Weatherford", "runtime": "DotNet",
              "executionProfile": "ScheduledOneShot", "entryPoint": "Weatherford.CompositionPresentation.EntryPoint",
              "minimumSdkVersion": "1.0.0",
              "assetRequirements": [
                { "role": "upstream", "minimumCount": 1, "maximumCount": 1, "requiredAssetTypeKey": "well", "requiredTraits": [] },
                { "role": "downstream", "minimumCount": 1, "maximumCount": 1, "requiredAssetTypeKey": "well", "requiredTraits": [] }
              ],
              "dataRequirements": [],
              "commandRequirements": []
            }
            """;
        var compositionRevisionId = Guid.NewGuid();
        var compositionRevision = new ConfiguredLogicRevision(compositionRevisionId, configuredLogicId, 1,
            "weatherford.composition-presentation", "1.0.0", compositionManifest, ExecutionMode.Shadow, "{}",
            ConfiguredLogicRevisionStatus.Active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            null,
            [
                new ConfiguredLogicAssetBinding("upstream", wells[0], "{}"),
                new ConfiguredLogicAssetBinding("downstream", wells[1], "{}"),
            ],
            []);
        var compositionCommands = ConfiguredExecutionSnapshot.Create(configuredLogic, compositionRevision, ExecutionTriggerKind.Manual, null);
        if (compositionCommands.Count != 1 || compositionCommands.Single().Assets.Count != 2)
            throw new InvalidOperationException("A composition module's roles must still run together in one command.");

        // The fan-out rule follows the View-bound role, not the number of roles a manifest declares: binding a View
        // to one one-well role of a multi-role module still gives one command per member, each with only its well.
        var viewOnUpstream = new ConfiguredLogicViewBinding(viewId, 2, connectionId, "upstream");
        var multiRoleViewRevision = compositionRevision with
        {
            AssetBindings = wells.Take(3).Select(id => new ConfiguredLogicAssetBinding("upstream", id, "{}")).ToArray(),
            View = viewOnUpstream,
        };
        var multiRoleCommands = ConfiguredExecutionSnapshot.Create(configuredLogic, multiRoleViewRevision, ExecutionTriggerKind.Manual, null, wells);
        if (multiRoleCommands.Count != 3 || multiRoleCommands.Any(command => command.Assets.Count != 1) ||
            !multiRoleCommands.Select(command => command.Assets.Single().AssetId).Order().SequenceEqual(wells.Take(3).Order()))
            throw new InvalidOperationException("A View bound to one one-well role of a multi-role module must fan out to one command per member.");

        // A fanned-out run carries one well, so a revision that also binds another role must fail closed rather
        // than run every member with the same shared well (validation rejects such a configuration up front).
        var mixedRevision = multiRoleViewRevision with
        {
            AssetBindings = [.. multiRoleViewRevision.AssetBindings, new ConfiguredLogicAssetBinding("downstream", wells[4], "{}")],
        };
        try
        {
            ConfiguredExecutionSnapshot.Create(configuredLogic, mixedRevision, ExecutionTriggerKind.Manual, null, wells);
            throw new InvalidOperationException("A fanned-out View revision that also binds another role must not build commands.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("other than the View", StringComparison.Ordinal))
        {
        }

        // Pending members are judged against the View's own role only.
        var pendingOnUpstream = ConfiguredExecutionSnapshot.GetPendingViewMembers(multiRoleViewRevision, wells);
        if (!pendingOnUpstream.Order().SequenceEqual(wells.Skip(3).Order()))
            throw new InvalidOperationException("GetPendingViewMembers must compare live members with the View role's bindings only.");

        // A fanned-out manual click gets one execution id per well, stable on replay, and none of them can collide
        // with the single-asset id of the same request (even for a View holding one member).
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var perWell = wells.Select(id => ManualShadowRequestService.DeriveExecutionId(userId, requestId, id)).ToArray();
        if (perWell.Distinct().Count() != wells.Length ||
            perWell.Contains(ManualShadowRequestService.DeriveExecutionId(userId, requestId)) ||
            !perWell.SequenceEqual(wells.Select(id => ManualShadowRequestService.DeriveExecutionId(userId, requestId, id))))
            throw new InvalidOperationException("Per-well manual execution ids must be distinct, replay-stable and separate from the single-asset id.");

        Console.WriteLine("ConfiguredExecutionSnapshot fans a one-well module out to every live View member, drops removed/unresolved members, keeps composition modules combined, and fans out the View role of a multi-role module.");
    }
}
