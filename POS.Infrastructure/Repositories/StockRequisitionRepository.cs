using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using POS.Domain.Common;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace POS.Infrastructure.Repositories;

public class StockRequisitionRepository : GenericRepository<StockRequisition>, IStockRequisitionRepository
{
    public StockRequisitionRepository(RetailOsDbContext context) : base(context)
    {
    }

    private IQueryable<StockRequisition> BuildTenantScopedQuery()
    {
        var tenantContext = _context.GetService<ITenantContext>();
        var query = _dbSet.IgnoreQueryFilters();

        if (tenantContext.TenantId.HasValue)
            query = query.Where(r => r.TenantId == tenantContext.TenantId.Value);

        if (tenantContext.StoreId.HasValue)
            query = query.Where(r => r.RequestingStoreId == tenantContext.StoreId.Value);

        return query;
    }

    public override async Task<StockRequisition?> GetByIdAsync(Guid id)
    {
        return await BuildTenantScopedQuery()
            .Include(r => r.RequestingStore)
            .Include(r => r.CreatedBy)
            .Include(r => r.ReviewedBy)
            .Include(r => r.Items)
                .ThenInclude(i => i.Variant)
                    .ThenInclude(v => v.Product)
            .Include(r => r.FulfillmentOrders)
                .ThenInclude(o => o.SourceStore)
            .Include(r => r.FulfillmentOrders)
                .ThenInclude(o => o.DestinationStore)
            .FirstOrDefaultAsync(r => r.Id == id);
    }

    public override async Task<PagedResult<StockRequisition>> GetPagedAsync(int pageNumber, int pageSize)
    {
        var query = BuildTenantScopedQuery();
        var count = await query.CountAsync();
        var items = await query
            .Include(r => r.RequestingStore)
            .Include(r => r.CreatedBy)
            .Include(r => r.ReviewedBy)
            .Include(r => r.Items)
                .ThenInclude(i => i.Variant)
                    .ThenInclude(v => v.Product)
            .OrderByDescending(r => r.CreatedAt)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return new PagedResult<StockRequisition>
        {
            Items = items,
            TotalCount = count,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }
}
