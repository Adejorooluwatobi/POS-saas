using Microsoft.EntityFrameworkCore;
using POS.Domain.Entities;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;

namespace POS.Infrastructure.Repositories;

public class RoleRepository : GenericRepository<Role>, IRoleRepository
{
    public RoleRepository(RetailOsDbContext context) : base(context)
    {
    }

    public async Task<bool> ExistsByNameAsync(Guid tenantId, string name, Guid? excludeRoleId = null)
    {
        var normalized = name.Trim().ToLower();
        return await _dbSet.AnyAsync(r =>
            r.TenantId == tenantId &&
            r.Name.ToLower() == normalized &&
            (!excludeRoleId.HasValue || r.Id != excludeRoleId.Value));
    }
}
