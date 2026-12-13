using POS.Domain.Entities;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace POS.Infrastructure.Repositories;

public class ProductRepository : GenericRepository<Product>, IProductRepository
{
    public ProductRepository(RetailOsDbContext context) : base(context)
    {
    }

    public override async Task<IEnumerable<Product>> GetAllAsync()
    {
        return await _context.Products
            .Include(p => p.Category)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Barcodes)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Inventories)
                    .ThenInclude(i => i.Store)
            .Include(p => p.StoreOverrides)
            .AsSplitQuery()
            .ToListAsync();
    }

    public override async Task<Product?> GetByIdAsync(Guid id)
    {
        return await _context.Products
            .Include(p => p.Category)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Barcodes)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Inventories)
                    .ThenInclude(i => i.Store)
            .Include(p => p.StoreOverrides)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == id);
    }

    public override async Task<POS.Domain.Common.PagedResult<Product>> GetPagedAsync(int pageNumber, int pageSize)
    {
        var query = _context.Products
            .Include(p => p.Category)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Barcodes)
            .Include(p => p.Variants)
                .ThenInclude(v => v.Inventories)
                    .ThenInclude(i => i.Store)
            .Include(p => p.StoreOverrides)
            .AsSplitQuery();
        var count = await query.CountAsync();
        var items = await query.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToListAsync();

        return new POS.Domain.Common.PagedResult<Product>
        {
            Items = items,
            TotalCount = count,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }
}
