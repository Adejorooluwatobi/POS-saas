using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;

namespace POS.Infrastructure.Repositories;

public class ProductVariantRepository : GenericRepository<ProductVariant>, IProductVariantRepository
{
    public ProductVariantRepository(RetailOsDbContext context) : base(context)
    {
    }

    public override async Task<ProductVariant?> GetByIdAsync(Guid id)
    {
        var tenantContext = _context.GetService<ITenantContext>();
        var query = _context.ProductVariants.IgnoreQueryFilters();

        if (tenantContext.TenantId.HasValue)
        {
            query = query.Where(v => v.TenantId == tenantContext.TenantId.Value);
        }

        return await query
            .Include(v => v.Product)
            .FirstOrDefaultAsync(v => v.Id == id);
    }

    public async Task<IEnumerable<ProductVariant>> GetByProductIdAsync(Guid productId)
    {
        return await _context.ProductVariants
            .Where(v => v.ProductId == productId)
            .ToListAsync();
    }

    public async Task<ProductVariant?> GetByBarcodeAsync(string barcode)
    {
        return await _context.ProductVariants
            .Include(v => v.Barcodes)
            .FirstOrDefaultAsync(v => 
                (v.Barcode == barcode || v.Barcodes.Any(b => b.BarcodeValue == barcode)) 
                && v.IsActive);
    }
}
