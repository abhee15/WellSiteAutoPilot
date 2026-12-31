using Microsoft.EntityFrameworkCore;
using WellSiteAutoPilot.Application.Security;

namespace WellSiteAutoPilot.Persistence.Security;

public sealed class CurrentRoleNamesQuery(WellSiteAutoPilotDbContext db, TimeProvider clock) : ICurrentRoleNamesQuery
{
    public async Task<IReadOnlyCollection<string>> GetRoleNamesAsync(AccessSubject subject,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return await ScopedAccessQueries.RoleNames(db, subject.UserId, subject.Groups, clock.GetUtcNow())
            .OrderBy(name => name).ToArrayAsync(cancellationToken);
    }
}
