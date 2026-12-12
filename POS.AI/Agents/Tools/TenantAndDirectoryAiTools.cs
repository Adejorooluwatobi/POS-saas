using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using POS.AI.Models;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface ITenantAndDirectoryAiTools : IPosAiToolModule
{
    Task<TenantDirectoryReportDto> ListRegisteredTenantsAsync(string? searchQuery = null, CancellationToken cancellationToken = default);
    Task<StoreDirectoryReportDto> ListStoresAndBranchesAsync(Guid? tenantId = null, CancellationToken cancellationToken = default);
    Task<RetailNetworkOverviewDto> GetRetailNetworkOverviewAsync(CancellationToken cancellationToken = default);
}

public class TenantAndDirectoryAiTools : ITenantAndDirectoryAiTools
{
    private readonly ITenantRepository _tenantRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly ICustomerRepository _customerRepository;
    private readonly IStaffRepository _staffRepository;
    private readonly IGiftCardRepository _giftCardRepository;
    private readonly ITenantContext _tenantContext;

    public string ModuleKey => "tenant-directory";
    public string ModuleName => "Live Database Directory (Tenants, Stores, Catalog & Network)";

    public TenantAndDirectoryAiTools(
        ITenantRepository tenantRepository,
        IStoreRepository storeRepository,
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        ICustomerRepository customerRepository,
        IStaffRepository staffRepository,
        IGiftCardRepository giftCardRepository,
        ITenantContext tenantContext)
    {
        _tenantRepository = tenantRepository;
        _storeRepository = storeRepository;
        _productRepository = productRepository;
        _categoryRepository = categoryRepository;
        _customerRepository = customerRepository;
        _staffRepository = staffRepository;
        _giftCardRepository = giftCardRepository;
        _tenantContext = tenantContext;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "ListRegisteredTenants", "Queries live registered companies/tenants from PostgreSQL with slug, email, active status, store count, and staff count.", "Directory", false),
        new(ModuleKey, ModuleName, "ListStoresAndBranches", "Queries live registered store branches from PostgreSQL.", "Directory", false),
        new(ModuleKey, ModuleName, "GetRetailNetworkOverview", "Queries real-time counts and sample records across tenants, stores, products, categories, customers, staff, and gift cards.", "Directory", false)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(ListRegisteredTenantsPromptAsync, "ListRegisteredTenants", "Lists all companies or tenants currently registered in the application database."),
        AIFunctionFactory.Create(ListStoresPromptAsync, "ListStoresAndBranches", "Lists registered store branches in the application database."),
        AIFunctionFactory.Create(GetRetailNetworkOverviewAsync, "GetRetailNetworkOverview", "Gets live counts of tenants, stores, products, categories, staff, customers, and gift cards.")
    ];

    [Description("Lists all registered companies/tenants in PostgreSQL.")]
    private Task<TenantDirectoryReportDto> ListRegisteredTenantsPromptAsync(
        [Description("Optional name or slug search filter")] string? searchQuery = null,
        CancellationToken cancellationToken = default)
        => ListRegisteredTenantsAsync(searchQuery, cancellationToken);

    [Description("Lists store branches in PostgreSQL.")]
    private Task<StoreDirectoryReportDto> ListStoresPromptAsync(
        CancellationToken cancellationToken = default)
        => ListStoresAndBranchesAsync(null, cancellationToken);

    public async Task<TenantDirectoryReportDto> ListRegisteredTenantsAsync(
        string? searchQuery = null,
        CancellationToken cancellationToken = default)
    {
        var query = _tenantRepository.GetQueryable()
            .Where(t => !t.IsDeleted);

        if (!_tenantContext.IsSuperAdmin && _tenantContext.TenantId.HasValue)
        {
            var scopedTenantId = _tenantContext.TenantId.Value;
            query = query.Where(t => t.Id == scopedTenantId);
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(t =>
                t.BusinessName.ToLower().Contains(q) ||
                t.Slug.ToLower().Contains(q) ||
                t.ContactEmail.ToLower().Contains(q));
        }

        var tenants = await SafeToListAsync(query.OrderByDescending(t => t.CreatedAt), cancellationToken);

        var storeList = await SafeToListAsync(
            _storeRepository.GetQueryable().Select(s => new { s.TenantId }),
            cancellationToken);
        var staffList = await SafeToListAsync(
            _staffRepository.GetQueryable().Where(s => !s.IsDeleted).Select(s => new { s.TenantId }),
            cancellationToken);

        var storeCounts = storeList.GroupBy(s => s.TenantId).ToDictionary(g => g.Key, g => g.Count());
        var staffCounts = staffList.GroupBy(s => s.TenantId).ToDictionary(g => g.Key, g => g.Count());

        var items = tenants.Select(t => new TenantSummaryItemDto(
            Id: t.Id,
            BusinessName: t.BusinessName,
            Slug: t.Slug,
            ContactEmail: t.ContactEmail,
            ContactPhone: t.ContactPhone,
            Country: t.Country,
            IsActive: t.IsActive,
            StoreCount: storeCounts.GetValueOrDefault(t.Id, 0),
            StaffCount: staffCounts.GetValueOrDefault(t.Id, 0),
            CreatedAt: t.CreatedAt
        )).ToList();

        var activeCount = items.Count(t => t.IsActive);
        string summary;
        if (items.Count == 0)
        {
            summary = "No registered companies/tenants matched your scope in the database.";
        }
        else
        {
            var lines = items.Select((t, i) =>
                $"{i + 1}. {t.BusinessName} (Slug: {t.Slug} • Email: {t.ContactEmail} • {(t.IsActive ? "ACTIVE" : "SUSPENDED")} • {t.StoreCount} store(s), {t.StaffCount} staff)");
            summary = $"There are {items.Count} registered company/tenant account(s) ({activeCount} active): {string.Join("; ", lines)}.";
        }

        return new TenantDirectoryReportDto(
            TotalTenants: items.Count,
            ActiveTenants: activeCount,
            Tenants: items,
            Summary: summary
        );
    }

    public async Task<StoreDirectoryReportDto> ListStoresAndBranchesAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _storeRepository.GetQueryable();
        var scopedTenant = tenantId ?? (_tenantContext.IsSuperAdmin ? null : _tenantContext.TenantId);
        if (scopedTenant.HasValue)
        {
            query = query.Where(s => s.TenantId == scopedTenant.Value);
        }

        var stores = await SafeToListAsync(query.OrderBy(s => s.Name), cancellationToken);
        var items = stores.Select(s => new StoreDirectoryItemDto(
            Id: s.Id,
            TenantId: s.TenantId,
            Code: s.Code,
            Name: s.Name,
            City: s.City,
            Address: s.Address,
            IsActive: s.IsActive
        )).ToList();

        var summary = items.Count == 0
            ? "No stores or branches were found in the current scope."
            : $"Found {items.Count} store branch(es): {string.Join("; ", items.Select((s, i) => $"{i + 1}. {s.Name} [{s.Code}] ({s.City} • {(s.IsActive ? "Active" : "Inactive")})"))}.";

        return new StoreDirectoryReportDto(
            TotalStores: items.Count,
            Stores: items,
            Summary: summary
        );
    }

    public async Task<RetailNetworkOverviewDto> GetRetailNetworkOverviewAsync(
        CancellationToken cancellationToken = default)
    {
        var tenantQuery = _tenantRepository.GetQueryable().Where(t => !t.IsDeleted);
        if (!_tenantContext.IsSuperAdmin && _tenantContext.TenantId.HasValue)
        {
            var scopedTenantId = _tenantContext.TenantId.Value;
            tenantQuery = tenantQuery.Where(t => t.Id == scopedTenantId);
        }

        var tenants = await SafeToListAsync(tenantQuery.OrderByDescending(t => t.CreatedAt), cancellationToken);
        var storeCount = await SafeCountAsync(_storeRepository.GetQueryable(), cancellationToken);
        var products = await SafeToListAsync(
            _productRepository.GetQueryable().OrderBy(p => p.Name).Select(p => p.Name),
            cancellationToken);
        var categoryCount = await SafeCountAsync(_categoryRepository.GetQueryable(), cancellationToken);
        var customerCount = await SafeCountAsync(_customerRepository.GetQueryable(), cancellationToken);
        var staffCount = await SafeCountAsync(_staffRepository.GetQueryable().Where(s => !s.IsDeleted), cancellationToken);
        var giftCardCount = await SafeCountAsync(_giftCardRepository.GetQueryable(), cancellationToken);

        var sampleTenants = tenants.Take(5).Select(t => t.BusinessName).ToList();
        var sampleProducts = products.Take(5).ToList();

        var summary =
            $"Live RetailOS Database Summary: {tenants.Count} tenant(s), {storeCount} store(s), " +
            $"{products.Count} product(s) across {categoryCount} category(ies), {staffCount} staff member(s), " +
            $"{customerCount} customer(s), and {giftCardCount} gift card(s)." +
            (sampleTenants.Count > 0 ? $" Tenants: {string.Join(", ", sampleTenants)}." : string.Empty);

        return new RetailNetworkOverviewDto(
            TotalTenants: tenants.Count,
            TotalStores: storeCount,
            TotalProducts: products.Count,
            TotalCategories: categoryCount,
            TotalCustomers: customerCount,
            TotalStaff: staffCount,
            TotalGiftCards: giftCardCount,
            SampleTenants: sampleTenants,
            SampleProducts: sampleProducts,
            Summary: summary
        );
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        return query is IAsyncEnumerable<T>
            ? await query.ToListAsync(cancellationToken)
            : query.ToList();
    }

    private static async Task<int> SafeCountAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        return query is IAsyncEnumerable<T>
            ? await query.CountAsync(cancellationToken)
            : query.Count();
    }
}
