using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Security;
using WellSiteAutoPilot.Persistence.Assets;
using WellSiteAutoPilot.Persistence.ConfiguredLogic;
using WellSiteAutoPilot.Persistence.Executions;
using WellSiteAutoPilot.Persistence.Recommendations;

namespace WellSiteAutoPilot.Persistence.Security;

/// <summary>
/// Composable SQL predicates for direct-user and verified Windows-group grants. Permission and Asset scope
/// always match within one active grant. Apply ordering/paging/projection only
/// after these predicates. This is query preparation for #76, not a runtime
/// authority switch or a transaction boundary for authorizing mutations.
/// </summary>
public static partial class ScopedAccessQueries
{
    public static IQueryable<AssetTypeEntity> AssetTypes(WellSiteAutoPilotDbContext db, AccessSubject subject,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(subject);
        var administrators = AdministratorGrants(db, subject.UserId, subject.Groups, nowUtc);
        var broadReads = ResourceGrants(db, subject.UserId, WellSitePermissions.AssetsRead, subject.Groups, nowUtc)
            .Where(grant => grant.ScopeKind == "AllAssets");
        var catalogManagers = DeploymentGrants(db, subject.UserId, WellSitePermissions.AssetTypesManage, subject.Groups, nowUtc);
        var readableAssets = Assets(db, subject.UserId, WellSitePermissions.AssetsRead, subject.Groups, nowUtc);
        // Full type-catalog visibility belongs to those who manage the catalog (including a type that no Asset
        // uses yet) and to protected administrators with all-assets read. A scoped reader receives only metadata
        // used by its readable Assets.
        return db.AssetTypes.AsNoTracking().Where(type =>
            catalogManagers.Any() || administrators.Any() && broadReads.Any() ||
            readableAssets.Any(asset => asset.AssetTypeId == type.Id));
    }

    public static IQueryable<AssetEntity> Assets(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (userId == Guid.Empty || !ProductPermissionCatalog.Definitions.Any(item =>
                item.Key == permission && item.ScopeKind == "ResourceScoped"))
            return db.Assets.AsNoTracking().Where(_ => false);

        var assignments = ResourceGrants(db, userId, permission, membership, nowUtc);
        var bindings = db.AccessGrantAssets.AsNoTracking();
        return db.Assets.AsNoTracking().Where(asset => asset.IsActive && asset.Id != Guid.Empty &&
            assignments.Any(grant => grant.ScopeKind == "AllAssets" ||
                bindings.Any(binding => binding.GrantId == grant.Id && binding.AssetId == asset.Id)));
    }

    /// <summary>Usable resource grants, even when no Asset exists yet.</summary>
    public static IQueryable<AccessGrantEntity> ResourceGrants(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!ProductPermissionCatalog.Definitions.Any(item =>
                item.Key == permission && item.ScopeKind == "ResourceScoped"))
            return db.AccessGrants.AsNoTracking().Where(_ => false);
        return ValidResourceScopes(db, EligibleGrants(db, userId, permission, membership, nowUtc));
    }

    private static IQueryable<AccessGrantEntity> ValidResourceScopes(
        WellSiteAutoPilotDbContext db, IQueryable<AccessGrantEntity> assignments)
    {
        var bindings = db.AccessGrantAssets.AsNoTracking();
        var activeAssets = db.Assets.AsNoTracking()
            .Where(asset => asset.IsActive && asset.Id != Guid.Empty);
        return assignments.Where(grant =>
            (grant.ScopeKind == "AllAssets" && !bindings.Any(binding => binding.GrantId == grant.Id)) ||
            (grant.ScopeKind == "ExactAssets" &&
             bindings.Any(binding => binding.GrantId == grant.Id) &&
             bindings.Count(binding => binding.GrantId == grant.Id) <=
                ScopedGrantEvaluator.MaximumExactAssetsPerGrant &&
             !bindings.Any(binding => binding.GrantId == grant.Id &&
                !activeAssets.Any(asset => asset.Id == binding.AssetId))));
    }

    /// <summary>
    /// One SQL query for coarse permission hints. Each permission must match a
    /// complete usable assignment of its own scope kind. No implied wildcard.
    /// </summary>
    public static IQueryable<string> Permissions(WellSiteAutoPilotDbContext db, Guid userId,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var assignments = EligibleAssignments(db, userId, membership, nowUtc);
        var resourceGrants = ValidResourceScopes(db, assignments);
        var bindings = db.AccessGrantAssets.AsNoTracking();
        var resourceKeys = ProductPermissionCatalog.Definitions
            .Where(item => item.ScopeKind == "ResourceScoped").Select(item => item.Key).ToArray();
        var globalKeys = ProductPermissionCatalog.Definitions
            .Where(item => item.ScopeKind == "DeploymentWide").Select(item => item.Key).ToArray();
        var administrators = db.RoleDefinitions.AsNoTracking().Where(role => role.IsSystem && role.Key == "admin");
        return db.RolePermissions.AsNoTracking().Where(permission =>
            (resourceKeys.Contains(permission.Permission) &&
             resourceGrants.Any(grant => grant.RoleId == permission.RoleId)) ||
            (globalKeys.Contains(permission.Permission) &&
             (permission.Permission != WellSitePermissions.SecurityManage ||
                administrators.Any(role => role.Id == permission.RoleId)) && assignments.Any(grant =>
                grant.RoleId == permission.RoleId && grant.ScopeKind == "DeploymentWide" &&
                !bindings.Any(binding => binding.GrantId == grant.Id))))
            .Select(permission => permission.Permission).Distinct();
    }

    /// <summary>
    /// Names of the active roles that give the caller at least one permission right now, through a usable
    /// direct or verified-group grant. Display data for the person's own account summary, never authority:
    /// a grant only counts here under the same scope rules <see cref="Permissions"/> applies.
    /// </summary>
    public static IQueryable<string> RoleNames(WellSiteAutoPilotDbContext db, Guid userId,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var assignments = EligibleAssignments(db, userId, membership, nowUtc);
        var resourceGrants = ValidResourceScopes(db, assignments);
        var bindings = db.AccessGrantAssets.AsNoTracking();
        var deploymentGrants = assignments.Where(grant =>
            grant.ScopeKind == "DeploymentWide" && !bindings.Any(binding => binding.GrantId == grant.Id));
        var resourceKeys = ProductPermissionCatalog.Definitions
            .Where(item => item.ScopeKind == "ResourceScoped").Select(item => item.Key).ToArray();
        var globalKeys = ProductPermissionCatalog.Definitions
            .Where(item => item.ScopeKind == "DeploymentWide").Select(item => item.Key).ToArray();
        var permissions = db.RolePermissions.AsNoTracking();
        return db.RoleDefinitions.AsNoTracking().Where(role =>
                (resourceGrants.Any(grant => grant.RoleId == role.Id) &&
                 permissions.Any(item => item.RoleId == role.Id && resourceKeys.Contains(item.Permission))) ||
                (deploymentGrants.Any(grant => grant.RoleId == role.Id) &&
                 permissions.Any(item => item.RoleId == role.Id && globalKeys.Contains(item.Permission))))
            .Select(role => role.Name).Distinct();
    }

    // ADR-006 initially reserves security administration for protected system
    // administrators. A custom role containing security.manage does not bypass
    // that separate privilege-class boundary.
    public static IQueryable<AccessGrantEntity> AdministratorGrants(
        WellSiteAutoPilotDbContext db, Guid userId,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null) =>
        DeploymentGrants(db, userId, WellSitePermissions.SecurityManage, membership, nowUtc)
            .Where(grant => db.RoleDefinitions.Any(role => role.Id == grant.RoleId && role.IsSystem && role.Key == "admin"));

    public static IQueryable<AccessGrantEntity> DeploymentGrants(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!ProductPermissionCatalog.Definitions.Any(item =>
                item.Key == permission && item.ScopeKind == "DeploymentWide"))
            return db.AccessGrants.AsNoTracking().Where(_ => false);
        var bindings = db.AccessGrantAssets.AsNoTracking();
        return EligibleGrants(db, userId, permission, membership, nowUtc)
            .Where(grant => grant.ScopeKind == "DeploymentWide" &&
                !bindings.Any(binding => binding.GrantId == grant.Id));
    }

    private static IQueryable<AccessGrantEntity> EligibleGrants(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership, DateTimeOffset? nowUtc)
    {
        if (!ProductPermissionCatalog.IsKnown(permission))
            return db.AccessGrants.AsNoTracking().Where(_ => false);
        var permissions = db.RolePermissions.AsNoTracking();
        return EligibleAssignments(db, userId, membership, nowUtc).Where(grant =>
            permissions.Any(item => item.RoleId == grant.RoleId && item.Permission == permission));
    }

    private static IQueryable<AccessGrantEntity> EligibleAssignments(
        WellSiteAutoPilotDbContext db, Guid userId,
        VerifiedGroupMembership? membership, DateTimeOffset? nowUtc)
    {
        if (userId == Guid.Empty) return db.AccessGrants.AsNoTracking().Where(_ => false);
        var directoryId = membership?.DirectoryId;
        var groupIds = membership is not null && nowUtc is { } observed &&
            membership.IsUsableFor(userId, observed)
            ? membership.GroupIds.ToArray() : Array.Empty<string>();
        var users = db.Users.AsNoTracking();
        var roles = db.RoleDefinitions.AsNoTracking();
        return db.AccessGrants.AsNoTracking().Where(grant =>
            grant.Id != Guid.Empty && grant.RoleId != Guid.Empty && grant.IsActive && grant.Revision >= 1 &&
            users.Any(user => user.Id == userId && user.IsActive) &&
            ((grant.SubjectKind == "User" && grant.UserId == userId && grant.GroupId == null) ||
             (grant.SubjectKind == "Group" && grant.UserId == null && grant.GroupId != null &&
              grant.DirectoryId == directoryId && groupIds.Contains(grant.GroupId))) &&
            roles.Any(role => role.Id == grant.RoleId && role.IsActive && role.Revision >= 1));
    }

    public static IQueryable<ConfiguredLogicEntity> ConfiguredLogic(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var query = db.ConfiguredLogicDefinitions.AsNoTracking();
        if (permission is not (WellSitePermissions.ConfiguredLogicRead or
            WellSitePermissions.ConfiguredLogicManage))
            return query.Where(_ => false);

        var assets = Assets(db, userId, permission, membership, nowUtc);
        var revisions = db.ConfiguredLogicRevisions.AsNoTracking();
        var bindings = db.ConfiguredLogicAssetBindings.AsNoTracking();
        var inputs = db.ConfiguredLogicDataBindings.AsNoTracking();
        // Detail responses disclose every revision, not just the active one.
        // Every revision must have a target; check input source Assets too.
        return query.Where(definition =>
            revisions.Any(revision => revision.ConfiguredLogicId == definition.Id) &&
            !revisions.Any(revision => revision.ConfiguredLogicId == definition.Id &&
                (!bindings.Any(binding => binding.RevisionId == revision.Id) ||
                 bindings.Any(binding => binding.RevisionId == revision.Id &&
                     !assets.Any(asset => asset.Id == binding.AssetId)) ||
                 inputs.Any(input => input.RevisionId == revision.Id &&
                     !assets.Any(asset => asset.Id == input.AssetId)))));
    }

    public static IQueryable<ExecutionEntity> Executions(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var query = db.Executions.AsNoTracking();
        if (permission is not (WellSitePermissions.ExecutionsRead or
            WellSitePermissions.ExecutionsRequest))
            return query.Where(_ => false);

        var assets = Assets(db, userId, permission, membership, nowUtc);
        var scopes = db.ExecutionAssetScopes.AsNoTracking();
        // V1 discloses its target column; V2/V3 disclose immutable snapshots.
        // Do not authorize from the configuration's current, mutable bindings.
        return query.Where(execution =>
            (execution.RequestContractVersion == 1 || execution.RequestContractVersion == 2 || execution.RequestContractVersion == 3) &&
            (execution.RequestContractVersion != 1 || execution.AssetId != null) &&
            (execution.AssetId == null || assets.Any(asset => asset.Id == execution.AssetId)) &&
            scopes.Any(scope => scope.ExecutionId == execution.Id) &&
            !scopes.Any(scope => scope.ExecutionId == execution.Id &&
                !assets.Any(asset => asset.Id == scope.AssetId)));
    }

    public static IQueryable<RecommendationEntity> Recommendations(
        WellSiteAutoPilotDbContext db, Guid userId, string permission,
        VerifiedGroupMembership? membership = null, DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var query = db.Recommendations.AsNoTracking();
        if (permission is not (WellSitePermissions.RecommendationsRead or
            WellSitePermissions.RecommendationsDecide))
            return query.Where(_ => false);

        var assets = Assets(db, userId, permission, membership, nowUtc);
        return query.Where(recommendation =>
            assets.Any(asset => asset.Id == recommendation.AssetId));
    }
}
