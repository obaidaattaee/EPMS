using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

internal sealed class IdentityProviderStatus(IamDbContext db) : IIdentityProviderStatus
{
    public Task<int> ActiveCountAsync(CancellationToken ct) => db.Idps.AsNoTracking().CountAsync(i => i.Status == "active", ct);
}
