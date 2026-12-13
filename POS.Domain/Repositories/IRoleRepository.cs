using POS.Domain.Entities;

namespace POS.Domain.Repositories;

public interface IRoleRepository : IGenericRepository<Role>
{
    Task<bool> ExistsByNameAsync(Guid tenantId, string name, Guid? excludeRoleId = null);
}
