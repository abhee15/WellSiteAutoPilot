namespace WellSiteAutoPilot.Application.Security;

/// <summary>
/// Names of the roles the signed-in person holds right now, for their own account summary. Display data only:
/// permission keys and resource checks decide what anyone may do, never these names.
/// </summary>
public interface ICurrentRoleNamesQuery
{
    Task<IReadOnlyCollection<string>> GetRoleNamesAsync(AccessSubject subject,
        CancellationToken cancellationToken = default);
}
