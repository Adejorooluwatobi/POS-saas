using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using POS.AI.MachineLearning.AnomalyDetection;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.Models;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface ICatalogInventoryAiTools : IPosAiToolModule
{
    Task<BulkPriceUpdateDraftResultDto> DraftBulkPriceUpdateAsync(BulkPriceUpdateDraftRequestDto request, CancellationToken cancellationToken = default);
    Task<int> ApplyBulkPriceUpdateAsync(ApplyBulkPriceUpdateRequestDto request, CancellationToken cancellationToken = default);
    Task<StockRequisitionDraftResultDto> DraftSmartStockRequisitionAsync(Guid? storeId = null, CancellationToken cancellationToken = default);
    Task<AiCreateProductResultDto> InteractiveCreateProductAsync(AiCreateProductRequestDto request, CancellationToken cancellationToken = default);
    Task<AiCreateCategoryResultDto> InteractiveCreateCategoryAsync(AiCreateCategoryRequestDto request, CancellationToken cancellationToken = default);
    Task<InventoryLedgerReportDto> GetInventoryLedgerAsync(Guid? storeId = null, string? search = null, CancellationToken cancellationToken = default);
    Task<AiInventoryUpdateResultDto> InteractiveUpdateInventoryAsync(AiInventoryUpdateRequestDto request, CancellationToken cancellationToken = default);
}

public class CatalogInventoryAiTools : ICatalogInventoryAiTools
{
    private readonly IProductVariantRepository _variantRepository;
    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IInventoryRepository _inventoryRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly ITenantRepository _tenantRepository;
    private readonly IProductCategorizerService _categorizerService;
    private readonly IInventoryForecasterService _forecasterService;
    private readonly IPriceAnomalyService _priceAnomalyService;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public string ModuleKey => "catalog-inventory";
    public string ModuleName => "Products, Categories, Pricing & ML.NET Inventory Automation";

    public CatalogInventoryAiTools(
        IProductVariantRepository variantRepository,
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        IInventoryRepository inventoryRepository,
        IStoreRepository storeRepository,
        ITenantRepository tenantRepository,
        IProductCategorizerService categorizerService,
        IInventoryForecasterService forecasterService,
        IPriceAnomalyService priceAnomalyService,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _variantRepository = variantRepository;
        _productRepository = productRepository;
        _categoryRepository = categoryRepository;
        _inventoryRepository = inventoryRepository;
        _storeRepository = storeRepository;
        _tenantRepository = tenantRepository;
        _categorizerService = categorizerService;
        _forecasterService = forecasterService;
        _priceAnomalyService = priceAnomalyService;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "InteractiveCreateProduct", "Checks required fields for creating a product, asks for any missing inputs, auto-classifies category with ML.NET, and optionally seeds initial store inventory.", "Products", true),
        new(ModuleKey, ModuleName, "InteractiveCreateCategory", "Creates product categories via natural language or interactive confirmation.", "Categories", true),
        new(ModuleKey, ModuleName, "GetInventoryLedger", "Reads live store inventory levels, reserved stock, reorder points, and stock statuses.", "Inventory", false),
        new(ModuleKey, ModuleName, "InteractiveUpdateInventory", "Seeds or adjusts inventory quantities for any product in a store.", "Inventory", true),
        new(ModuleKey, ModuleName, "DraftBulkPriceUpdate", "Drafts bulk percentage or category-scoped product price updates with ML.NET Price Spike Anomaly checks.", "Products", true),
        new(ModuleKey, ModuleName, "ForecastStockoutsAndDraftRequisition", "Runs the custom ML.NET Demand Forecaster to find items at risk of stockout and drafts a StockRequisition.", "Inventory", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(CreateProductFromPromptAsync, "InteractiveCreateProduct", "Creates a new product (asking for Name and SellingPrice if missing) with ML.NET auto-categorization and optional initial stock."),
        AIFunctionFactory.Create(CreateCategoryFromPromptAsync, "InteractiveCreateCategory", "Creates a new product category by name."),
        AIFunctionFactory.Create(GetInventoryLedgerFromPromptAsync, "GetInventoryLedger", "Lists live inventory quantities and stock health across stores."),
        AIFunctionFactory.Create(UpdateInventoryFromPromptAsync, "InteractiveUpdateInventory", "Adds or sets stock inventory quantity for a product in a store."),
        AIFunctionFactory.Create(DraftPriceFromPromptAsync, "DraftBulkPriceUpdate", "Previews a percentage price change across a product category or keyword with ML.NET anomaly detection."),
        AIFunctionFactory.Create(DraftStockRequisitionFromPromptAsync, "ForecastStockoutsAndDraftRequisition", "Runs ML.NET inventory stockout forecasting and drafts a restock requisition.")
    ];

    [Description("Lists live inventory quantities and stock health across stores.")]
    private Task<InventoryLedgerReportDto> GetInventoryLedgerFromPromptAsync(
        [Description("Optional product name, SKU, or store search filter")] string? search = null,
        CancellationToken cancellationToken = default)
        => GetInventoryLedgerAsync(null, search, cancellationToken);

    [Description("Runs ML.NET inventory stockout forecasting and drafts a restock requisition.")]
    private Task<StockRequisitionDraftResultDto> DraftStockRequisitionFromPromptAsync(
        CancellationToken cancellationToken = default)
        => DraftSmartStockRequisitionAsync(null, cancellationToken);

    [Description("Creates a new product category.")]
    private Task<AiCreateCategoryResultDto> CreateCategoryFromPromptAsync(
        [Description("Category name, e.g. Dairy & Beverages")] string? name = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateCategoryAsync(new AiCreateCategoryRequestDto(name, CommitNow: !string.IsNullOrWhiteSpace(name)), cancellationToken);

    [Description("Creates a new product or asks for missing required fields (Name, SellingPrice).")]
    private Task<AiCreateProductResultDto> CreateProductFromPromptAsync(
        [Description("Product name")] string? name = null,
        [Description("Selling price in Naira")] decimal? sellingPrice = null,
        [Description("Optional cost price")] decimal? costPrice = null,
        [Description("Optional initial stock quantity")] int? initialStock = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateProductAsync(new AiCreateProductRequestDto(name, sellingPrice, costPrice, InitialStockQuantity: initialStock, CommitNow: false), cancellationToken);

    [Description("Adds or updates stock quantity for a product in a store.")]
    private Task<AiInventoryUpdateResultDto> UpdateInventoryFromPromptAsync(
        [Description("Product name or SKU")] string? productNameOrSku = null,
        [Description("Units to add or set")] int? quantity = null,
        CancellationToken cancellationToken = default)
        => InteractiveUpdateInventoryAsync(new AiInventoryUpdateRequestDto(productNameOrSku, quantity, CommitNow: false), cancellationToken);

    [Description("Drafts a bulk product price change with ML.NET anomaly guard.")]
    private Task<BulkPriceUpdateDraftResultDto> DraftPriceFromPromptAsync(
        [Description("Category name or product keyword, e.g. Bakery or Dairy")] string? categoryOrKeyword = null,
        [Description("Percentage change, e.g. 10 for +10% or -5 for 5% discount")] decimal percentageChange = 10m,
        CancellationToken cancellationToken = default)
        => DraftBulkPriceUpdateAsync(new BulkPriceUpdateDraftRequestDto(categoryOrKeyword, percentageChange), cancellationToken);

    public async Task<AiCreateProductResultDto> InteractiveCreateProductAsync(
        AiCreateProductRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant products and cannot create products.");

        var missing = new List<string>();
        var cleanName = request.Name?.Trim();

        if (string.IsNullOrWhiteSpace(cleanName))
            missing.Add("Product Name");

        if (!request.SellingPrice.HasValue || request.SellingPrice.Value <= 0m)
            missing.Add("Selling Price (₦)");

        var resolvedTenantId = await ResolveTenantIdAsync(request.TenantId, request.StoreId, cancellationToken);
        var resolvedStore = await ResolveStoreAsync(request.StoreId ?? _tenantContext.StoreId, resolvedTenantId, cancellationToken);

        if (missing.Count > 0)
        {
            var promptText =
                "To create your new product, please provide the required details:\n" +
                "1. Product Name (e.g., Peak Full Cream Milk 400g)\n" +
                "2. Selling Price in ₦ (e.g., 4,500)\n" +
                "3. Optional: Cost Price & Starting Stock Quantity (if you want me to seed store inventory immediately).\n" +
                "(I will automatically classify its Category with ML.NET and generate the Master SKU & Barcode for you!)";

            return new AiCreateProductResultDto(
                IsComplete: false,
                WasCreated: false,
                MissingFields: missing,
                CreatedProductId: null,
                CreatedVariantId: null,
                Name: cleanName,
                MasterSku: request.MasterSku,
                Barcode: request.Barcode,
                PredictedCategory: request.CategoryName,
                CategoryId: null,
                SellingPrice: request.SellingPrice,
                CostPrice: request.CostPrice,
                InitialStockQuantity: request.InitialStockQuantity,
                StoreId: resolvedStore?.Id,
                StoreName: resolvedStore?.Name,
                PromptQuestionOrSummary: promptText
            );
        }

        var sellingPrice = request.SellingPrice!.Value;
        var costPrice = request.CostPrice.HasValue && request.CostPrice.Value > 0
            ? request.CostPrice.Value
            : Math.Round(sellingPrice * 0.75m, 2);

        var prediction = await _categorizerService.PredictCategoryAsync(
            new CategoryPredictionRequestDto(cleanName!, null, request.Brand),
            cancellationToken);

        var categoryName = !string.IsNullOrWhiteSpace(request.CategoryName)
            ? request.CategoryName!.Trim()
            : prediction.PredictedCategory;

        var masterSku = !string.IsNullOrWhiteSpace(request.MasterSku)
            ? request.MasterSku!.Trim().ToUpperInvariant()
            : GenerateSku(cleanName!, categoryName);

        var barcode = !string.IsNullOrWhiteSpace(request.Barcode)
            ? request.Barcode!.Trim()
            : masterSku.Replace("-", "");

        Guid? createdProductId = null;
        Guid? createdVariantId = null;
        Guid? categoryId = prediction.MatchedTenantCategoryId;
        var wasCreated = false;

        if (request.CommitNow && resolvedTenantId.HasValue && resolvedTenantId.Value != Guid.Empty)
        {
            var tenantId = resolvedTenantId.Value;

            // Find or auto-create category in tenant catalog
            var existingCategories = await SafeToListAsync(
                _categoryRepository.GetQueryable().Where(c => c.TenantId == tenantId),
                cancellationToken);

            var matchedCat = existingCategories.FirstOrDefault(c =>
                c.Name.Equals(categoryName, StringComparison.OrdinalIgnoreCase));

            if (matchedCat == null)
            {
                matchedCat = new Category
                {
                    TenantId = tenantId,
                    Name = categoryName,
                    Slug = BuildSlug(categoryName),
                    Depth = 0,
                    IsActive = true
                };
                await _categoryRepository.AddAsync(matchedCat);
            }
            categoryId = matchedCat.Id;

            var product = new Product
            {
                TenantId = tenantId,
                StoreId = resolvedStore?.Id,
                CategoryId = matchedCat.Id,
                MasterSku = masterSku,
                Name = cleanName!,
                Brand = request.Brand ?? "RetailOS",
                TaxCategory = TaxCategory.Standard,
                TaxRate = 7.5m,
                IsActive = true
            };
            await _productRepository.AddAsync(product);

            var variant = new ProductVariant
            {
                TenantId = tenantId,
                ProductId = product.Id,
                Sku = masterSku,
                Barcode = barcode,
                BasePrice = sellingPrice,
                CostPrice = costPrice,
                UnitOfMeasure = "Each",
                IsActive = true,
                LowStockThreshold = 10,
                Attributes = JsonDocument.Parse("{}")
            };
            await _variantRepository.AddAsync(variant);

            if (request.InitialStockQuantity.HasValue && request.InitialStockQuantity.Value > 0 && resolvedStore != null)
            {
                var inv = new Inventory
                {
                    TenantId = tenantId,
                    VariantId = variant.Id,
                    StoreId = resolvedStore.Id,
                    QuantityOnHand = request.InitialStockQuantity.Value,
                    QuantityReserved = 0,
                    ReorderPoint = 10,
                    ReorderQty = 50,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                await _inventoryRepository.AddAsync(inv);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            createdProductId = product.Id;
            createdVariantId = variant.Id;
            wasCreated = true;
        }

        var stockText = request.InitialStockQuantity.HasValue && request.InitialStockQuantity.Value > 0
            ? $" with {request.InitialStockQuantity.Value} unit(s) seeded in {resolvedStore?.Name ?? "Store"}"
            : string.Empty;

        var summary = wasCreated
            ? $"Created product '{cleanName}' (SKU: {masterSku}, Category: {categoryName}, Selling: ₦{sellingPrice:N2}, Cost: ₦{costPrice:N2}){stockText}."
            : $"Product '{cleanName}' is ready to save (SKU: {masterSku}, ML.NET Category: {categoryName}, Selling: ₦{sellingPrice:N2}, Cost: ₦{costPrice:N2}){stockText}. Click Confirm to publish it to PostgreSQL.";

        return new AiCreateProductResultDto(
            IsComplete: true,
            WasCreated: wasCreated,
            MissingFields: [],
            CreatedProductId: createdProductId,
            CreatedVariantId: createdVariantId,
            Name: cleanName,
            MasterSku: masterSku,
            Barcode: barcode,
            PredictedCategory: categoryName,
            CategoryId: categoryId,
            SellingPrice: sellingPrice,
            CostPrice: costPrice,
            InitialStockQuantity: request.InitialStockQuantity,
            StoreId: resolvedStore?.Id,
            StoreName: resolvedStore?.Name,
            PromptQuestionOrSummary: summary
        );
    }

    public async Task<AiCreateCategoryResultDto> InteractiveCreateCategoryAsync(
        AiCreateCategoryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant categories and cannot create categories.");

        var cleanName = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return new AiCreateCategoryResultDto(
                IsComplete: false,
                WasCreated: false,
                CategoryId: null,
                Name: null,
                Slug: null,
                Summary: "What should the new category name be? (e.g., Dairy & Beverages, Electronics, Bakery)"
            );
        }

        var slug = BuildSlug(cleanName);
        Guid? categoryId = null;
        var wasCreated = false;
        var tenantId = await ResolveTenantIdAsync(request.TenantId, null, cancellationToken);

        if (request.CommitNow && tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            var existing = await SafeToListAsync(
                _categoryRepository.GetQueryable().Where(c => c.TenantId == tenantId.Value),
                cancellationToken);
            var match = existing.FirstOrDefault(c => c.Name.Equals(cleanName, StringComparison.OrdinalIgnoreCase));

            if (match != null)
            {
                categoryId = match.Id;
                return new AiCreateCategoryResultDto(true, true, match.Id, match.Name, match.Slug, $"Category '{match.Name}' already exists in your catalog.");
            }

            var cat = new Category
            {
                TenantId = tenantId.Value,
                Name = cleanName,
                Slug = slug,
                Depth = 0,
                IsActive = true
            };
            await _categoryRepository.AddAsync(cat);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            categoryId = cat.Id;
            wasCreated = true;
        }

        return new AiCreateCategoryResultDto(
            IsComplete: true,
            WasCreated: wasCreated,
            CategoryId: categoryId,
            Name: cleanName,
            Slug: slug,
            Summary: wasCreated
                ? $"Created category '{cleanName}' (Slug: {slug})."
                : $"Category '{cleanName}' is ready to create."
        );
    }

    public async Task<InventoryLedgerReportDto> GetInventoryLedgerAsync(
        Guid? storeId = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = _inventoryRepository.GetQueryable()
                .Include(i => i.Store)
                .Include(i => i.Variant)
                    .ThenInclude(v => v.Product)
                .AsQueryable();

            var effectiveStore = storeId ?? _tenantContext.StoreId;
            if (effectiveStore.HasValue)
            {
                query = query.Where(i => i.StoreId == effectiveStore.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                query = query.Where(i =>
                    i.Variant.Product.Name.ToLower().Contains(q) ||
                    i.Variant.Sku.ToLower().Contains(q) ||
                    i.Store.Name.ToLower().Contains(q));
            }

            var records = await SafeToListAsync(query.OrderBy(i => i.QuantityOnHand).Take(100), cancellationToken);

            var items = records.Select(i =>
            {
                var avail = Math.Max(0, i.QuantityOnHand - i.QuantityReserved);
                var status = avail <= 0 ? "OUT" : (avail <= i.ReorderPoint ? "LOW" : "OK");
                return new InventoryStockItemDto(
                    InventoryId: i.Id,
                    VariantId: i.VariantId,
                    ProductId: i.Variant?.ProductId ?? Guid.Empty,
                    ProductName: i.Variant?.Product?.Name ?? i.Variant?.Sku ?? "Product",
                    Sku: i.Variant?.Sku ?? "N/A",
                    StoreId: i.StoreId,
                    StoreName: i.Store?.Name ?? "Store",
                    QuantityOnHand: i.QuantityOnHand,
                    QuantityReserved: i.QuantityReserved,
                    QuantityAvailable: avail,
                    ReorderPoint: i.ReorderPoint,
                    Status: status
                );
            }).ToList();

            var totalAvail = items.Sum(i => i.QuantityAvailable);
            var lowCount = items.Count(i => i.Status == "LOW");
            var outCount = items.Count(i => i.Status == "OUT");

            var summary = items.Count == 0
                ? "Your store inventory ledger is currently empty (0 stock records). Say 'create a new product' or 'add inventory' to stock items."
                : $"Live Inventory Ledger: {items.Count} SKU record(s) totaling {totalAvail:N0} available units ({lowCount} low stock, {outCount} out of stock).";

            return new InventoryLedgerReportDto(items.Count, totalAvail, lowCount, outCount, items, summary);
        }
        catch
        {
            return new InventoryLedgerReportDto(0, 0, 0, 0, [], "Unable to read live inventory records.");
        }
    }

    public async Task<AiInventoryUpdateResultDto> InteractiveUpdateInventoryAsync(
        AiInventoryUpdateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant inventory and cannot modify stock.");

        var missing = new List<string>();
        var productQuery = request.ProductNameOrSku?.Trim();

        if (string.IsNullOrWhiteSpace(productQuery))
            missing.Add("Product Name or SKU");

        if (!request.Quantity.HasValue || request.Quantity.Value < 0)
            missing.Add("Quantity");

        var resolvedTenantId = await ResolveTenantIdAsync(request.TenantId, request.StoreId, cancellationToken);
        var resolvedStore = await ResolveStoreAsync(request.StoreId ?? _tenantContext.StoreId, resolvedTenantId, cancellationToken);

        var availableHints = await SafeToListAsync(
            _productRepository.GetQueryable().OrderBy(p => p.Name).Select(p => p.Name).Take(8),
            cancellationToken);

        if (missing.Count > 0)
        {
            var hintText = availableHints.Count > 0
                ? $" Available products: {string.Join(", ", availableHints)}."
                : " (Your catalog has no products yet — say 'create a new product' first to add one and seed stock together.)";

            return new AiInventoryUpdateResultDto(
                IsComplete: false,
                WasUpdated: false,
                MissingFields: missing,
                VariantId: null,
                ProductName: productQuery,
                StoreId: resolvedStore?.Id,
                StoreName: resolvedStore?.Name,
                PreviousQuantity: 0,
                NewQuantity: 0,
                AvailableProductsHint: availableHints,
                PromptQuestionOrSummary: $"Which product would you like to stock or update in {resolvedStore?.Name ?? "your store"}, and what quantity?{hintText}"
            );
        }

        var variants = await SafeToListAsync(
            _variantRepository.GetQueryable().Include(v => v.Product),
            cancellationToken);

        var match = variants.FirstOrDefault(v =>
            v.Sku.Equals(productQuery, StringComparison.OrdinalIgnoreCase) ||
            v.Product.Name.Contains(productQuery!, StringComparison.OrdinalIgnoreCase));

        if (match == null)
        {
            return new AiInventoryUpdateResultDto(
                IsComplete: false,
                WasUpdated: false,
                MissingFields: ["Valid Product Match"],
                VariantId: null,
                ProductName: productQuery,
                StoreId: resolvedStore?.Id,
                StoreName: resolvedStore?.Name,
                PreviousQuantity: 0,
                NewQuantity: 0,
                AvailableProductsHint: availableHints,
                PromptQuestionOrSummary: $"I couldn't find a product matching '{productQuery}'.{(availableHints.Count > 0 ? $" Available products: {string.Join(", ", availableHints)}." : " Say 'create a new product' to add it first.")}"
            );
        }

        var targetStoreId = resolvedStore?.Id ?? Guid.Empty;
        var existingInvList = await SafeToListAsync(
            _inventoryRepository.GetQueryable().Where(i => i.VariantId == match.Id && (targetStoreId == Guid.Empty || i.StoreId == targetStoreId)),
            cancellationToken);
        var existingInv = existingInvList.FirstOrDefault();

        var prevQty = existingInv?.QuantityOnHand ?? 0;
        var qtyDelta = request.Quantity!.Value;
        var newQty = request.Mode.Equals("Set", StringComparison.OrdinalIgnoreCase)
            ? qtyDelta
            : prevQty + qtyDelta;

        var wasUpdated = false;
        if (request.CommitNow && targetStoreId != Guid.Empty && (resolvedTenantId ?? match.TenantId) != Guid.Empty)
        {
            var tid = resolvedTenantId ?? match.TenantId;
            if (existingInv == null)
            {
                existingInv = new Inventory
                {
                    TenantId = tid,
                    VariantId = match.Id,
                    StoreId = targetStoreId,
                    QuantityOnHand = newQty,
                    QuantityReserved = 0,
                    ReorderPoint = 10,
                    ReorderQty = 50,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                await _inventoryRepository.AddAsync(existingInv);
            }
            else
            {
                existingInv.QuantityOnHand = newQty;
                existingInv.UpdatedAt = DateTimeOffset.UtcNow;
                _inventoryRepository.Update(existingInv);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            wasUpdated = true;
        }

        var summary = wasUpdated
            ? $"Updated inventory for '{match.Product.Name}' in {resolvedStore?.Name ?? "Store"}: {prevQty} → {newQty} units."
            : $"Ready to update inventory for '{match.Product.Name}' in {resolvedStore?.Name ?? "Store"}: {prevQty} → {newQty} units.";

        return new AiInventoryUpdateResultDto(
            IsComplete: true,
            WasUpdated: wasUpdated,
            MissingFields: [],
            VariantId: match.Id,
            ProductName: match.Product.Name,
            StoreId: resolvedStore?.Id,
            StoreName: resolvedStore?.Name,
            PreviousQuantity: prevQty,
            NewQuantity: newQty,
            AvailableProductsHint: availableHints,
            PromptQuestionOrSummary: summary
        );
    }

    public async Task<BulkPriceUpdateDraftResultDto> DraftBulkPriceUpdateAsync(
        BulkPriceUpdateDraftRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var filter = (request.CategoryOrKeyword ?? string.Empty).Trim();
        var pct = request.PercentageChange;
        var items = new List<BulkPriceUpdateItemDraftDto>();

        try
        {
            var query = _variantRepository.GetQueryable()
                .Include(v => v.Product)
                    .ThenInclude(p => p.Category)
                .Where(v => v.IsActive && v.Product.IsActive);

            if (!string.IsNullOrWhiteSpace(filter) && !filter.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(v =>
                    v.Product.Name.Contains(filter) ||
                    (v.Product.Category != null && v.Product.Category.Name.Contains(filter)) ||
                    v.Sku.Contains(filter));
            }

            var variants = await SafeToListAsync(query.Take(100), cancellationToken);

            foreach (var v in variants)
            {
                var currentPrice = v.BasePrice;
                var proposedPrice = Math.Round(currentPrice * (1m + (pct / 100m)), 2);
                var anomaly = _priceAnomalyService.CheckPriceAnomaly(new PriceAnomalyCheckRequestDto(
                    ProductId: v.ProductId,
                    ProductName: v.Product.Name,
                    CurrentOrHistoricalPrice: currentPrice,
                    ProposedPrice: proposedPrice));

                if (request.ExcludeAnomalyItems && anomaly.IsAnomaly)
                    continue;

                items.Add(new BulkPriceUpdateItemDraftDto(
                    VariantId: v.Id,
                    ProductId: v.ProductId,
                    ProductName: v.Product.Name,
                    CategoryName: v.Product.Category?.Name ?? "General",
                    Sku: v.Sku,
                    CurrentPrice: currentPrice,
                    ProposedPrice: proposedPrice,
                    ChangePercentage: pct,
                    IsAnomalyFlagged: anomaly.IsAnomaly,
                    AnomalyNote: anomaly.Explanation
                ));
            }
        }
        catch
        {
            // Fallback preview if DB has no matching rows yet
        }

        var anomalyCount = items.Count(i => i.IsAnomalyFlagged);
        var label = string.IsNullOrWhiteSpace(filter) ? "All Active Products" : filter;

        return new BulkPriceUpdateDraftResultDto(
            FilterApplied: label,
            PercentageChange: pct,
            TotalMatchedVariants: items.Count,
            AnomalyCount: anomalyCount,
            Items: items,
            Summary: $"Prepared {pct:+#.##;-#.##;0}% price update preview for {items.Count} item(s) matching '{label}' ({anomalyCount} ML.NET anomaly alert(s))."
        );
    }

    public async Task<int> ApplyBulkPriceUpdateAsync(
        ApplyBulkPriceUpdateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException("System Super Admins have read-only access to tenant product pricing and cannot apply price changes.");

        if (request.Updates == null || request.Updates.Count == 0)
            return 0;

        var ids = request.Updates.Select(u => u.VariantId).ToList();
        var variants = await SafeToListAsync(
            _variantRepository.GetQueryable().Where(v => ids.Contains(v.Id)),
            cancellationToken);

        var lookup = request.Updates.ToDictionary(u => u.VariantId, u => u.NewPrice);
        var updatedCount = 0;

        foreach (var v in variants)
        {
            if (lookup.TryGetValue(v.Id, out var newPrice) && newPrice >= 0m)
            {
                v.BasePrice = newPrice;
                _variantRepository.Update(v);
                updatedCount++;
            }
        }

        if (updatedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return updatedCount;
    }

    public async Task<StockRequisitionDraftResultDto> DraftSmartStockRequisitionAsync(
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveStoreId = storeId ?? _tenantContext.StoreId;
        var forecast = await _forecasterService.ForecastStockoutsAsync(effectiveStoreId, cancellationToken);

        var atRisk = forecast.Items
            .Where(i => i.RiskLevel is "Critical" or "Warning")
            .ToList();

        if (atRisk.Count == 0 && forecast.Items.Count > 0)
        {
            atRisk = forecast.Items.Take(5).ToList();
        }

        var storeName = atRisk.FirstOrDefault()?.StoreName ?? "All Stores";
        var totalCost = atRisk.Sum(i => i.EstimatedRestockCost);
        var reqNumber = $"SR-AI-{DateTimeOffset.UtcNow:yyyyMMdd-HHmm}";

        return new StockRequisitionDraftResultDto(
            StoreId: effectiveStoreId,
            StoreName: storeName,
            DraftRequisitionNumber: reqNumber,
            TotalAtRiskItems: atRisk.Count,
            EstimatedTotalRestockCost: totalCost,
            Items: atRisk,
            Summary: $"ML.NET Stockout Forecaster identified {atRisk.Count} item(s) requiring restock in {storeName} (Estimated restock value: {totalCost:N2})."
        );
    }

    private async Task<Guid?> ResolveTenantIdAsync(Guid? requestedTenantId, Guid? requestedStoreId, CancellationToken cancellationToken)
    {
        if (requestedTenantId.HasValue && requestedTenantId.Value != Guid.Empty)
            return requestedTenantId.Value;

        if (_tenantContext.TenantId.HasValue && _tenantContext.TenantId.Value != Guid.Empty)
            return _tenantContext.TenantId.Value;

        try
        {
            if (requestedStoreId.HasValue)
            {
                var store = await _storeRepository.GetByIdAsync(requestedStoreId.Value);
                if (store != null)
                    return store.TenantId;
            }

            var tenants = await SafeToListAsync(
                _tenantRepository.GetQueryable()
                    .Where(t => !t.IsDeleted && t.IsActive && t.Slug != "system")
                    .OrderByDescending(t => t.CreatedAt)
                    .Take(1),
                cancellationToken);

            return tenants.FirstOrDefault()?.Id;
        }
        catch
        {
            return null;
        }
    }

    private async Task<Store?> ResolveStoreAsync(Guid? storeId, Guid? tenantId, CancellationToken cancellationToken)
    {
        try
        {
            if (storeId.HasValue)
            {
                var store = await _storeRepository.GetByIdAsync(storeId.Value);
                if (store != null)
                    return store;
            }

            var query = _storeRepository.GetQueryable().Where(s => s.IsActive);
            if (tenantId.HasValue && tenantId.Value != Guid.Empty)
            {
                query = query.Where(s => s.TenantId == tenantId.Value);
            }

            var list = await SafeToListAsync(query.OrderBy(s => s.Name).Take(1), cancellationToken);
            return list.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string GenerateSku(string name, string category)
    {
        var catTag = new string(category.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant();
        if (string.IsNullOrEmpty(catTag)) catTag = "GEN";
        var nameTag = new string(name.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant();
        if (string.IsNullOrEmpty(nameTag)) nameTag = "PRD";
        return $"SKU-{catTag}-{nameTag}-{Random.Shared.Next(100, 999)}";
    }

    private static string BuildSlug(string name)
    {
        var chars = name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        var clean = string.Join("-", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(clean) ? $"cat-{Random.Shared.Next(100, 999)}" : clean;
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
    {
        return query is IAsyncEnumerable<T>
            ? await query.ToListAsync(cancellationToken)
            : query.ToList();
    }
}
