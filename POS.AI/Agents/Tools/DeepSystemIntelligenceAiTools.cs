using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.AI;
using POS.AI.Models;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface IDeepSystemIntelligenceAiTools : IPosAiToolModule
{
    Task<AiProductDeepProfileDto> InspectProductDeepDetailsAsync(string productQuery, CancellationToken cancellationToken = default);
    Task<AiCustomerDeepProfileDto> InspectCustomerDeepProfileAsync(string customerQuery, CancellationToken cancellationToken = default);
    Task<AiCategoryDeepReportDto> InspectCategoriesDeepAsync(string? categoryQuery = null, CancellationToken cancellationToken = default);
    Task<AiStaffLeaderboardReportDto> GetStaffPerformanceLeaderboardAsync(int lookbackDays = 30, string? storeOrStaffQuery = null, CancellationToken cancellationToken = default);
    Task<AiTerminalLeaderboardReportDto> GetTerminalPerformanceLeaderboardAsync(int lookbackDays = 30, string? storeQuery = null, CancellationToken cancellationToken = default);
    Task<AiTillSessionDeepReportDto> InspectTillSessionsDeepAsync(string? filterQuery = null, int limit = 20, CancellationToken cancellationToken = default);
    Task<AiPurchaseForensicsReportDto> InspectPurchaseAndCardForensicsAsync(string? searchQuery = null, int limit = 20, CancellationToken cancellationToken = default);
    Task<AiAuditLogDeepReportDto> InspectAuditLogsDeepAsync(string? searchQuery = null, int limit = 25, CancellationToken cancellationToken = default);
    Task<AiExpiringAndDeliveryReportDto> InspectExpiringBatchesAndDeliveriesAsync(string? storeOrProductQuery = null, int expiringWithinDays = 60, CancellationToken cancellationToken = default);
    Task<AiDailyBriefingReportDto> GetProactiveDailyBriefingAsync(CancellationToken cancellationToken = default);
    Task<AiInvoiceScanDraftResultDto> MatchExtractedInvoiceItemsAsync(string? supplierName, string? documentReference, string itemsJsonOrText, CancellationToken cancellationToken = default);
}

public class DeepSystemIntelligenceAiTools : IDeepSystemIntelligenceAiTools
{
    private readonly IProductRepository _productRepository;
    private readonly IProductVariantRepository _variantRepository;
    private readonly IProductBarcodeRepository _barcodeRepository;
    private readonly IStoreProductOverrideRepository _overrideRepository;
    private readonly IInventoryRepository _inventoryRepository;
    private readonly IInventoryOrderRepository _orderRepository;
    private readonly IStockMovementRepository _movementRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly ICustomerRepository _customerRepository;
    private readonly IGiftCardRepository _giftCardRepository;
    private readonly IGiftCardTransactionRepository _giftCardTxRepository;
    private readonly IStaffRepository _staffRepository;
    private readonly ITerminalRepository _terminalRepository;
    private readonly ITillSessionRepository _tillSessionRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly ITenantContext _tenantContext;

    public string ModuleKey => "deep-system-intelligence";
    public string ModuleName => "Full-System 360° Product, Customer, Staff/Terminal Leaderboards & Forensics";

    public DeepSystemIntelligenceAiTools(
        IProductRepository productRepository,
        IProductVariantRepository variantRepository,
        IProductBarcodeRepository barcodeRepository,
        IStoreProductOverrideRepository overrideRepository,
        IInventoryRepository inventoryRepository,
        IInventoryOrderRepository orderRepository,
        IStockMovementRepository movementRepository,
        ICategoryRepository categoryRepository,
        ICustomerRepository customerRepository,
        IGiftCardRepository giftCardRepository,
        IGiftCardTransactionRepository giftCardTxRepository,
        IStaffRepository staffRepository,
        ITerminalRepository terminalRepository,
        ITillSessionRepository tillSessionRepository,
        ITransactionRepository transactionRepository,
        IAuditLogRepository auditLogRepository,
        IStoreRepository storeRepository,
        ITenantContext tenantContext)
    {
        _productRepository = productRepository;
        _variantRepository = variantRepository;
        _barcodeRepository = barcodeRepository;
        _overrideRepository = overrideRepository;
        _inventoryRepository = inventoryRepository;
        _orderRepository = orderRepository;
        _movementRepository = movementRepository;
        _categoryRepository = categoryRepository;
        _customerRepository = customerRepository;
        _giftCardRepository = giftCardRepository;
        _giftCardTxRepository = giftCardTxRepository;
        _staffRepository = staffRepository;
        _terminalRepository = terminalRepository;
        _tillSessionRepository = tillSessionRepository;
        _transactionRepository = transactionRepository;
        _auditLogRepository = auditLogRepository;
        _storeRepository = storeRepository;
        _tenantContext = tenantContext;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "InspectProductDeepDetails", "Full 360° lookup of any product by name, SKU, or barcode: stock left per store, selling price per store (including store overrides & promo rules), cost/margin, all barcodes, batch expiry dates, delivery origin (HQ/source store & driver), and stock movements.", "Products & Inventory", false),
        new(ModuleKey, ModuleName, "InspectCustomerDeepProfile", "Full 360° customer profile by name, phone, email, or loyalty card: tier, points, linked gift cards, lifetime spend, and recent purchases.", "Customers", false),
        new(ModuleKey, ModuleName, "InspectCategoriesDeep", "Lists all categories (or drills into a category) with product counts, total stock units, valuation, and sample items.", "Categories", false),
        new(ModuleKey, ModuleName, "GetStaffPerformanceLeaderboard", "Ranks best-selling staff/cashiers by completed sales revenue, transactions, units sold, average basket, and voids/refunds.", "Analytics & Staff", false),
        new(ModuleKey, ModuleName, "GetTerminalPerformanceLeaderboard", "Ranks best-selling POS terminals by revenue, transactions, live online/offline status, and active cashier.", "Analytics & Terminals", false),
        new(ModuleKey, ModuleName, "InspectTillSessionsDeep", "Read-only shift & cash drawer inspection showing opening float, sales total, expected vs closing cash, and cash variances.", "Till Sessions (Read-Only)", false),
        new(ModuleKey, ModuleName, "InspectPurchaseAndCardForensics", "Forensic inspection of sales transactions & gift card redemptions: which staff processed it, which terminal, which card/payment was used, and whether the buyer/cardholder was a Registered Customer or Anonymous/Walk-in.", "Forensics & Sales", false),
        new(ModuleKey, ModuleName, "InspectAuditLogsDeep", "Deep 'who did this' security audit trail with staff actor, store, terminal, IP address, and decoded field-level changes.", "Audit Logs (Read-Only)", false),
        new(ModuleKey, ModuleName, "InspectExpiringBatchesAndDeliveries", "Lists expired & soon-to-expire inventory batches across stores alongside recent stock deliveries and origin routes.", "Inventory & Expiry", false),
        new(ModuleKey, ModuleName, "GetProactiveDailyBriefing", "Generates a live morning briefing of expiring batches (<14d), low-stock risks, pending deliveries, cash drawer variances, and void spikes.", "Proactive Intelligence", false),
        new(ModuleKey, ModuleName, "MatchExtractedInvoiceItems", "Matches items extracted from an uploaded supplier invoice, waybill, or shelf tag photo against live PostgreSQL SKUs to prepare stock-receive drafts.", "Vision & Supply Chain", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(InspectProductDeepDetailsToolAsync, "InspectProductDeepDetails", "Finds a product by name, SKU, or barcode and returns stock left per store, selling price per store, cost/margin, all barcodes, batch expiry dates, where it was delivered from (HQ or store + driver), and recent stock movements."),
        AIFunctionFactory.Create(InspectCustomerDeepProfileToolAsync, "InspectCustomerDeepProfile", "Finds a customer by name, phone, email, or loyalty card and returns full profile, loyalty tier/points, linked gift cards, lifetime spend, and recent purchases."),
        AIFunctionFactory.Create(InspectCategoriesDeepToolAsync, "InspectCategoriesDeep", "Lists categories with product counts, total stock units, retail valuation, and products inside each category."),
        AIFunctionFactory.Create(GetStaffPerformanceLeaderboardToolAsync, "GetStaffPerformanceLeaderboard", "Finds the best-selling staff/cashiers ranked by sales revenue, transactions, units sold, and average basket."),
        AIFunctionFactory.Create(GetTerminalPerformanceLeaderboardToolAsync, "GetTerminalPerformanceLeaderboard", "Finds the best-selling POS terminals ranked by sales revenue, transactions, live online/offline status, and active shift."),
        AIFunctionFactory.Create(InspectTillSessionsDeepToolAsync, "InspectTillSessionsDeep", "READ-ONLY: Inspects open/closed till sessions, opening float, shift sales, expected vs counted cash, and cash drawer variances."),
        AIFunctionFactory.Create(InspectPurchaseAndCardForensicsToolAsync, "InspectPurchaseAndCardForensics", "READ-ONLY: Answers which staff/cashier and which payment/gift card purchased an item or made a sale, and whether the buyer or gift card is a Registered Customer or Anonymous/Walk-in."),
        AIFunctionFactory.Create(InspectAuditLogsDeepToolAsync, "InspectAuditLogsDeep", "READ-ONLY: Answers 'who did this' by searching security audit logs with actor name, store, terminal, action, and decoded old/new changes."),
        AIFunctionFactory.Create(InspectExpiringBatchesAndDeliveriesToolAsync, "InspectExpiringBatchesAndDeliveries", "Checks expired and expiring-soon inventory batches and recent stock deliveries (where goods were delivered from)."),
        AIFunctionFactory.Create(GetProactiveDailyBriefingToolAsync, "GetProactiveDailyBriefing", "Generates a live daily briefing of expiring stock, low-stock risks, pending deliveries, cash variances, and void spikes."),
        AIFunctionFactory.Create(MatchExtractedInvoiceItemsToolAsync, "MatchExtractedInvoiceItems", "When the user uploads a supplier invoice, delivery waybill, or shelf tag photo, pass the extracted line items here to match against live PostgreSQL SKUs and prepare a stock-receive draft card.")
    ];

    private bool IsCashierOnly()
        => string.Equals(_tenantContext.SystemRole, "Cashier", StringComparison.OrdinalIgnoreCase);

    private void EnsureManagerOrAbove(string featureName)
    {
        if (IsCashierOnly())
        {
            throw new UnauthorizedAccessException(
                $"Access restricted: {featureName} is available to Supervisors, Store Managers, and Admins only. " +
                "As a Cashier, you can look up product prices, barcodes, stock levels, categories, customer points, and gift card balances.");
        }
    }

    [Description("Generates a live morning briefing of expiring stock, low-stock risks, pending deliveries, cash variances, and void alerts.")]
    private Task<AiDailyBriefingReportDto> GetProactiveDailyBriefingToolAsync(CancellationToken cancellationToken = default)
        => GetProactiveDailyBriefingAsync(cancellationToken);

    [Description("Matches product lines extracted from an uploaded supplier invoice, waybill, or shelf-tag image against live PostgreSQL SKUs.")]
    private Task<AiInvoiceScanDraftResultDto> MatchExtractedInvoiceItemsToolAsync(
        [Description("Supplier or vendor name printed on the document, if visible")] string? supplierName = null,
        [Description("Invoice or waybill reference number, if visible")] string? documentReference = null,
        [Description("JSON array or newline list of items extracted from the photo, e.g. [{\"name\":\"Fanta 50cl\",\"quantity\":50,\"unitCost\":400,\"batchNumber\":\"BCH-01\",\"expiryDate\":\"2027-06-01\"}]")] string itemsJsonOrText = "",
        CancellationToken cancellationToken = default)
        => MatchExtractedInvoiceItemsAsync(supplierName, documentReference, itemsJsonOrText, cancellationToken);

    // ── Clean string/int LLM Tool Wrappers (No Guid? schemas!) ────────────

    [Description("Deep 360° lookup of a product by name, SKU, or barcode (stock per store, price per store, barcodes, expiry dates, delivery origin).")]
    private Task<AiProductDeepProfileDto> InspectProductDeepDetailsToolAsync(
        [Description("Product name, SKU, or barcode (e.g., 'Fanta', 'SKU-DAI-FAN-693')")] string productQuery,
        CancellationToken cancellationToken = default)
        => InspectProductDeepDetailsAsync(productQuery, cancellationToken);

    [Description("Deep 360° customer profile lookup by name, phone, email, or loyalty card number.")]
    private Task<AiCustomerDeepProfileDto> InspectCustomerDeepProfileToolAsync(
        [Description("Customer name, phone, email, or loyalty card number")] string customerQuery,
        CancellationToken cancellationToken = default)
        => InspectCustomerDeepProfileAsync(customerQuery, cancellationToken);

    [Description("Lists categories with product counts, stock units, and valuation, or drills into a specific category.")]
    private Task<AiCategoryDeepReportDto> InspectCategoriesDeepToolAsync(
        [Description("Optional category name filter (leave empty for all categories)")] string? categoryQuery = null,
        CancellationToken cancellationToken = default)
        => InspectCategoriesDeepAsync(categoryQuery, cancellationToken);

    [Description("Ranks best-selling staff/cashiers by sales revenue and transaction volume.")]
    private Task<AiStaffLeaderboardReportDto> GetStaffPerformanceLeaderboardToolAsync(
        [Description("Lookback days (default 30, e.g., 1 for today, 7 for week, 30 for month, 365 for year)")] int lookbackDays = 30,
        [Description("Optional store name or specific staff name filter")] string? storeOrStaffQuery = null,
        CancellationToken cancellationToken = default)
        => GetStaffPerformanceLeaderboardAsync(lookbackDays, storeOrStaffQuery, cancellationToken);

    [Description("Ranks best-selling POS terminals by sales revenue, transactions, and live status.")]
    private Task<AiTerminalLeaderboardReportDto> GetTerminalPerformanceLeaderboardToolAsync(
        [Description("Lookback days (default 30)")] int lookbackDays = 30,
        [Description("Optional store name filter")] string? storeQuery = null,
        CancellationToken cancellationToken = default)
        => GetTerminalPerformanceLeaderboardAsync(lookbackDays, storeQuery, cancellationToken);

    [Description("Inspects open and closed till sessions with sales totals and cash variances.")]
    private Task<AiTillSessionDeepReportDto> InspectTillSessionsDeepToolAsync(
        [Description("Optional filter by store name, staff name, terminal, or status ('open', 'closed', 'variance')")] string? filterQuery = null,
        [Description("Max sessions to return (default 20)")] int limit = 20,
        CancellationToken cancellationToken = default)
        => InspectTillSessionsDeepAsync(filterQuery, limit, cancellationToken);

    [Description("Inspects who bought what, which staff processed it, which card/payment was used, and whether the buyer/card was Registered or Anonymous.")]
    private Task<AiPurchaseForensicsReportDto> InspectPurchaseAndCardForensicsToolAsync(
        [Description("Optional filter: receipt #, gift card #, product name, customer name, staff name, 'anonymous', 'registered', or 'gift card'")] string? searchQuery = null,
        [Description("Max records to return (default 20)")] int limit = 20,
        CancellationToken cancellationToken = default)
        => InspectPurchaseAndCardForensicsAsync(searchQuery, limit, cancellationToken);

    [Description("Searches security audit logs to answer 'who did this' with actor name and decoded field changes.")]
    private Task<AiAuditLogDeepReportDto> InspectAuditLogsDeepToolAsync(
        [Description("Optional filter: staff name, entity type (Product, GiftCard, Inventory, Staff), action (Create, Update, Delete), or entity ID")] string? searchQuery = null,
        [Description("Max entries to return (default 25)")] int limit = 25,
        CancellationToken cancellationToken = default)
        => InspectAuditLogsDeepAsync(searchQuery, limit, cancellationToken);

    [Description("Checks expired/expiring-soon product batches and recent stock deliveries.")]
    private Task<AiExpiringAndDeliveryReportDto> InspectExpiringBatchesAndDeliveriesToolAsync(
        [Description("Optional store name or product name filter")] string? storeOrProductQuery = null,
        [Description("Days ahead to flag expiring soon (default 60)")] int expiringWithinDays = 60,
        CancellationToken cancellationToken = default)
        => InspectExpiringBatchesAndDeliveriesAsync(storeOrProductQuery, expiringWithinDays, cancellationToken);

    // ═════════════════════════════════════════════════════════════════════
    // 1. DEEP PRODUCT 360° PROFILE (STOCK, PER-STORE PRICE, BARCODES, EXPIRY, DELIVERY ORIGIN)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiProductDeepProfileDto> InspectProductDeepDetailsAsync(
        string productQuery,
        CancellationToken cancellationToken = default)
    {
        var q = (productQuery ?? string.Empty).Trim();
        var qLower = q.ToLowerInvariant();

        var allProducts = await SafeToListAsync(
            _productRepository.GetQueryable()
                .Include(p => p.Category)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Barcodes)
                .Include(p => p.Variants)
                    .ThenInclude(v => v.PricingRules)
                .Include(p => p.StoreOverrides),
            cancellationToken);

        var matchedProducts = string.IsNullOrWhiteSpace(qLower)
            ? allProducts.OrderBy(p => p.Name).Take(5).ToList()
            : allProducts.Where(p =>
                p.Name.ToLowerInvariant().Contains(qLower) ||
                p.MasterSku.ToLowerInvariant().Contains(qLower) ||
                (p.Brand != null && p.Brand.ToLowerInvariant().Contains(qLower)) ||
                p.Variants.Any(v =>
                    v.Sku.ToLowerInvariant().Contains(qLower) ||
                    v.Barcode.ToLowerInvariant().Contains(qLower) ||
                    v.Barcodes.Any(b => b.BarcodeValue.ToLowerInvariant().Contains(qLower))))
                .OrderByDescending(p => p.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p.IsActive)
                .ThenBy(p => p.Name)
                .ToList();

        // Fallback token matching if user included a store/city name alongside the product (e.g. "Fanta Lagos")
        if (matchedProducts.Count == 0 && qLower.Contains(' '))
        {
            var words = qLower.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToList();
            if (words.Count > 0)
            {
                matchedProducts = allProducts.Where(p =>
                    words.Any(w =>
                        p.Name.ToLowerInvariant().Contains(w) ||
                        p.MasterSku.ToLowerInvariant().Contains(w)))
                    .OrderByDescending(p => p.IsActive)
                    .ThenBy(p => p.Name)
                    .ToList();
            }
        }

        // Also check standalone ProductBarcode table in case navigation wasn't loaded in tests
        if (matchedProducts.Count == 0 && !string.IsNullOrWhiteSpace(qLower))
        {
            var barcodeMatches = await SafeToListAsync(
                _barcodeRepository.GetQueryable()
                    .Where(b => b.BarcodeValue.ToLower().Contains(qLower)),
                cancellationToken);
            var matchedVariantIds = barcodeMatches.Select(b => b.VariantId).ToHashSet();
            if (matchedVariantIds.Count > 0)
            {
                matchedProducts = allProducts
                    .Where(p => p.Variants.Any(v => matchedVariantIds.Contains(v.Id)))
                    .ToList();
            }
        }

        if (matchedProducts.Count == 0)
        {
            var hints = allProducts.Where(p => p.IsActive).Take(8).Select(p => $"{p.Name} ({p.MasterSku})").ToList();
            var hintText = hints.Count > 0 ? $" Available products: {string.Join(", ", hints)}." : "";
            return new AiProductDeepProfileDto(
                Found: false, ProductId: null, Name: q, MasterSku: "", CategoryName: "", Brand: null, Description: null,
                IsActive: false, BasePrice: 0m, CostPrice: null, RollPrice: null, PackPrice: null, TaxRate: 0m,
                TotalQuantityOnHand: 0, TotalQuantityAvailable: 0, TotalRetailValuation: 0m, TotalCostValuation: 0m,
                Barcodes: [], StoreBreakdowns: [], Batches: [], DeliveryHistory: [], RecentMovements: [],
                OtherMatchedProducts: hints,
                Summary: $"I couldn't find any product matching **'{q}'** in the catalog.{hintText}");
        }

        var product = matchedProducts[0];
        var otherMatches = matchedProducts.Skip(1).Take(5).Select(p => $"{p.Name} ({p.MasterSku})").ToList();

        // Ensure variants are loaded even if repository didn't populate navigation in unit tests
        var variants = product.Variants.Count > 0
            ? product.Variants.ToList()
            : await SafeToListAsync(
                _variantRepository.GetQueryable()
                    .Include(v => v.Barcodes)
                    .Include(v => v.PricingRules)
                    .Where(v => v.ProductId == product.Id),
                cancellationToken);

        var variantIds = variants.Select(v => v.Id).ToList();
        var primaryVariant = variants.FirstOrDefault(v => v.IsBaseUnit) ?? variants.FirstOrDefault();
        var basePrice = primaryVariant?.BasePrice ?? 0m;
        var costPrice = primaryVariant?.CostPrice;

        // Gather all barcodes across ProductVariant.Barcode + ProductBarcode
        var extraBarcodes = variantIds.Count > 0
            ? await SafeToListAsync(_barcodeRepository.GetQueryable().Where(b => variantIds.Contains(b.VariantId)), cancellationToken)
            : [];

        var allBarcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variants)
        {
            if (!string.IsNullOrWhiteSpace(v.Barcode)) allBarcodes.Add(v.Barcode.Trim());
            foreach (var b in v.Barcodes)
            {
                if (!string.IsNullOrWhiteSpace(b.BarcodeValue)) allBarcodes.Add(b.BarcodeValue.Trim());
            }
        }
        foreach (var b in extraBarcodes)
        {
            if (!string.IsNullOrWhiteSpace(b.BarcodeValue)) allBarcodes.Add(b.BarcodeValue.Trim());
        }

        // Load inventories + batches for this product's variants
        var inventories = variantIds.Count > 0
            ? await SafeToListAsync(
                _inventoryRepository.GetQueryable()
                    .Include(i => i.Store)
                    .Include(i => i.Batches)
                    .Where(i => variantIds.Contains(i.VariantId)),
                cancellationToken)
            : [];

        // Load store overrides (store-specific selling price, roll price, pack price)
        var storeOverrides = product.StoreOverrides.Count > 0
            ? product.StoreOverrides.ToList()
            : await SafeToListAsync(
                _overrideRepository.GetQueryable()
                    .Include(o => o.Store)
                    .Where(o => o.ProductId == product.Id),
                cancellationToken);

        var stores = await SafeToListAsync(_storeRepository.GetQueryable().Where(s => s.IsActive), cancellationToken);
        var storeLookup = stores.ToDictionary(s => s.Id, s => s);

        var now = DateTimeOffset.UtcNow;
        var activePricingRules = variants.SelectMany(v => v.PricingRules)
            .Where(r => r.IsActive && r.StartsAt <= now && r.EndsAt >= now)
            .ToList();

        // Build per-store stock + pricing breakdown
        var storeIdsToReport = inventories.Select(i => i.StoreId)
            .Union(storeOverrides.Select(o => o.StoreId))
            .Distinct()
            .ToList();

        var storeBreakdowns = new List<AiProductStoreBreakdownDto>();
        foreach (var sid in storeIdsToReport)
        {
            var storeInvs = inventories.Where(i => i.StoreId == sid).ToList();
            var storeObj = storeInvs.FirstOrDefault()?.Store
                           ?? (storeLookup.TryGetValue(sid, out var st) ? st : null);
            var storeName = storeObj?.Name ?? "Store";
            var storeCity = storeObj?.City;

            var qtyOnHand = storeInvs.Sum(i => i.QuantityOnHand);
            var qtyReserved = storeInvs.Sum(i => i.QuantityReserved);
            var qtyAvail = qtyOnHand - qtyReserved;
            var reorderPt = storeInvs.Select(i => i.ReorderPoint).DefaultIfEmpty(primaryVariant?.LowStockThreshold ?? 10).Max();
            var stockStatus = qtyAvail <= 0 ? "Out of Stock" : (qtyAvail <= reorderPt ? "Low Stock" : "In Stock");

            var ov = storeOverrides.FirstOrDefault(o => o.StoreId == sid);
            var storePromoRule = activePricingRules.FirstOrDefault(r => r.StoreId == sid)
                                 ?? activePricingRules.FirstOrDefault(r => r.StoreId == null);

            decimal effectivePrice = basePrice;
            string priceSource = "Standard Base Price";
            bool hasOverride = false;

            if (storePromoRule != null)
            {
                effectivePrice = storePromoRule.SalePrice;
                priceSource = storePromoRule.StoreId == sid ? "Active Store Promo Rule" : "Active Network Promo Rule";
                hasOverride = true;
            }
            else if (ov?.Price.HasValue == true)
            {
                effectivePrice = ov.Price.Value;
                priceSource = "Store Price Override";
                hasOverride = true;
            }

            var effectiveRoll = ov?.RollPrice ?? product.RollPrice;
            var effectivePack = ov?.PackPrice ?? product.PackPrice;
            var hideSensitiveFinancials = IsCashierOnly();
            var visibleCost = hideSensitiveFinancials ? (decimal?)null : costPrice;
            var marginPct = !hideSensitiveFinancials && effectivePrice > 0 && costPrice.HasValue
                ? Math.Round(((effectivePrice - costPrice.Value) / effectivePrice) * 100m, 1)
                : 0m;

            storeBreakdowns.Add(new AiProductStoreBreakdownDto(
                StoreId: sid,
                StoreName: storeName,
                StoreCity: storeCity,
                QuantityOnHand: qtyOnHand,
                QuantityReserved: qtyReserved,
                QuantityAvailable: qtyAvail,
                ReorderPoint: reorderPt,
                StockStatus: stockStatus,
                SellingPrice: effectivePrice,
                CostPrice: visibleCost,
                RollPrice: effectiveRoll,
                PackPrice: effectivePack,
                HasStorePriceOverride: hasOverride,
                PriceSource: priceSource,
                MarginPercent: marginPct,
                RetailValuation: hideSensitiveFinancials ? 0m : qtyAvail * effectivePrice
            ));
        }

        storeBreakdowns = storeBreakdowns.OrderByDescending(s => s.QuantityAvailable).ThenBy(s => s.StoreName).ToList();

        // Build batch & expiry list from Inventory.Batches
        var batchDtos = new List<AiProductBatchInfoDto>();
        foreach (var inv in inventories)
        {
            var sName = inv.Store?.Name ?? (storeLookup.TryGetValue(inv.StoreId, out var st) ? st.Name : "Store");
            foreach (var b in inv.Batches.OrderBy(x => x.ExpiryDate ?? DateTimeOffset.MaxValue))
            {
                int? daysLeft = b.ExpiryDate.HasValue ? (int)Math.Floor((b.ExpiryDate.Value - now).TotalDays) : null;
                var expStatus = !daysLeft.HasValue
                    ? "No Expiry Set"
                    : (daysLeft.Value < 0 ? "Expired" : (daysLeft.Value <= 30 ? "Expiring Soon" : "Fresh"));

                batchDtos.Add(new AiProductBatchInfoDto(
                    BatchNumber: b.BatchNumber,
                    StoreName: sName,
                    QuantityOnHand: b.QuantityOnHand,
                    QuantityAvailable: b.QuantityAvailable,
                    ProductionDate: b.ProductionDate,
                    ExpiryDate: b.ExpiryDate,
                    DaysUntilExpiry: daysLeft,
                    ExpiryStatus: expStatus
                ));
            }
        }

        // Build delivery origin trail ("where it was delivered from") from InventoryOrders
        var deliveryDtos = new List<AiProductDeliveryOriginDto>();
        if (variantIds.Count > 0)
        {
            var orders = await SafeToListAsync(
                _orderRepository.GetQueryable()
                    .Include(o => o.SourceStore)
                    .Include(o => o.DestinationStore)
                    .Include(o => o.ReceivedBy)
                    .Include(o => o.Items)
                    .Where(o => o.Items.Any(it => variantIds.Contains(it.VariantId)))
                    .OrderByDescending(o => o.ReceivedAt ?? o.DispatchedAt ?? o.CreatedAt)
                    .Take(10),
                cancellationToken);

            foreach (var ord in orders)
            {
                foreach (var it in ord.Items.Where(x => variantIds.Contains(x.VariantId)))
                {
                    var fromLabel = ord.SourceStore != null
                        ? ord.SourceStore.Name
                        : (ord.Type == InventoryOrderType.HqToStore ? "Central HQ Warehouse" : "External / HQ");
                    var toLabel = ord.DestinationStore?.Name ?? "Destination Store";

                    deliveryDtos.Add(new AiProductDeliveryOriginDto(
                        OrderNumber: ord.OrderNumber,
                        TransferType: ord.Type.ToString(),
                        DeliveredFrom: fromLabel,
                        DeliveredTo: toLabel,
                        Status: ord.Status.ToString(),
                        QuantityOrdered: it.QuantityOrdered,
                        QuantityReceived: it.QuantityReceived,
                        BatchNumber: it.BatchNumber,
                        ExpiryDate: it.ExpiryDate,
                        DriverName: ord.DriverName,
                        DriverPhone: ord.DriverPhone,
                        VehiclePlateNumber: ord.VehiclePlateNumber,
                        ReceivedByStaff: ord.ReceivedBy?.FullName,
                        DispatchedAt: ord.DispatchedAt,
                        ReceivedAt: ord.ReceivedAt,
                        CreatedAt: ord.CreatedAt
                    ));

                    // If InventoryBatch table had no row yet but the delivery recorded batch/expiry, surface it too!
                    if (!string.IsNullOrWhiteSpace(it.BatchNumber) &&
                        !batchDtos.Any(x => x.BatchNumber.Equals(it.BatchNumber, StringComparison.OrdinalIgnoreCase)))
                    {
                        int? daysLeft = it.ExpiryDate.HasValue ? (int)Math.Floor((it.ExpiryDate.Value - now).TotalDays) : null;
                        var expStatus = !daysLeft.HasValue
                            ? "No Expiry Set"
                            : (daysLeft.Value < 0 ? "Expired" : (daysLeft.Value <= 30 ? "Expiring Soon" : "Fresh"));

                        batchDtos.Add(new AiProductBatchInfoDto(
                            BatchNumber: it.BatchNumber,
                            StoreName: toLabel,
                            QuantityOnHand: it.QuantityReceived ?? it.QuantityOrdered,
                            QuantityAvailable: it.QuantityReceived ?? it.QuantityOrdered,
                            ProductionDate: it.ProductionDate,
                            ExpiryDate: it.ExpiryDate,
                            DaysUntilExpiry: daysLeft,
                            ExpiryStatus: expStatus
                        ));
                    }
                }
            }
        }

        // Recent stock movements
        var movementDtos = new List<AiProductStockMovementDto>();
        if (variantIds.Count > 0)
        {
            var moves = await SafeToListAsync(
                _movementRepository.GetQueryable()
                    .Include(m => m.Store)
                    .Where(m => variantIds.Contains(m.VariantId))
                    .OrderByDescending(m => m.CreatedAt)
                    .Take(10),
                cancellationToken);

            movementDtos = moves.Select(m => new AiProductStockMovementDto(
                StoreName: m.Store?.Name ?? (storeLookup.TryGetValue(m.StoreId, out var st) ? st.Name : "Store"),
                QuantityChange: m.QuantityChange,
                BalanceAfter: m.BalanceAfter,
                Reason: m.Reason,
                ReferenceType: m.ReferenceType,
                CreatedAt: m.CreatedAt
            )).ToList();
        }

        var totalOnHand = storeBreakdowns.Sum(s => s.QuantityOnHand);
        var totalAvail = storeBreakdowns.Sum(s => s.QuantityAvailable);
        var totalRetailVal = storeBreakdowns.Sum(s => s.RetailValuation);
        var totalCostVal = costPrice.HasValue ? totalAvail * costPrice.Value : 0m;
        var barcodeList = allBarcodes.ToList();
        var catName = product.Category?.Name ?? "Uncategorized";

        // Build rich human-readable summary
        var storeLines = storeBreakdowns.Count > 0
            ? string.Join("; ", storeBreakdowns.Select(s =>
                $"**{s.StoreName}**: **{s.QuantityAvailable:N0}** units ({s.StockStatus}) @ **₦{s.SellingPrice:N2}**" +
                (s.HasStorePriceOverride ? $" ({s.PriceSource})" : "")))
            : "No store stock rows seeded yet";

        var barcodeText = barcodeList.Count > 0 ? string.Join(", ", barcodeList.Select(b => $"`{b}`")) : "No barcode set";
        var expiryText = batchDtos.Count > 0
            ? string.Join("; ", batchDtos.Take(3).Select(b =>
                $"Batch `{b.BatchNumber}` ({b.StoreName}): {b.QuantityAvailable:N0} units, Exp: {(b.ExpiryDate.HasValue ? b.ExpiryDate.Value.ToString("MMM dd, yyyy") : "N/A")} ({b.ExpiryStatus})"))
            : "No dated inventory batches recorded yet";
        var deliveryText = deliveryDtos.Count > 0
            ? string.Join("; ", deliveryDtos.Take(3).Select(d =>
                $"`{d.OrderNumber}` from **{d.DeliveredFrom}** → **{d.DeliveredTo}** ({d.QuantityReceived ?? d.QuantityOrdered:N0} units, {d.Status}" +
                (!string.IsNullOrWhiteSpace(d.DriverName) ? $", Driver: {d.DriverName}" : "") + ")"))
            : "No movement/delivery orders recorded for this SKU yet";

        var cashierMode = IsCashierOnly();
        var visibleTopCost = cashierMode ? (decimal?)null : costPrice;
        var visibleRetailVal = cashierMode ? 0m : totalRetailVal;
        var visibleCostVal = cashierMode ? 0m : totalCostVal;

        var summary =
            $"**{product.Name}** (`{product.MasterSku}` • Category: **{catName}** • Base Price: **₦{basePrice:N2}**" +
            (visibleTopCost.HasValue ? $" • Cost: ₦{visibleTopCost.Value:N2}" : "") +
            $") — Total Stock: **{totalAvail:N0} units**" +
            (!cashierMode ? $" (Retail Value: ₦{visibleRetailVal:N2}).\n" : ".\n") +
            $"• **Per-Store Stock & Price:** {storeLines}.\n" +
            $"• **Barcodes:** {barcodeText}.\n" +
            $"• **Expiry & Batches:** {expiryText}.\n" +
            $"• **Delivery Origin:** {deliveryText}.";

        return new AiProductDeepProfileDto(
            Found: true,
            ProductId: product.Id,
            Name: product.Name,
            MasterSku: product.MasterSku,
            CategoryName: catName,
            Brand: product.Brand,
            Description: product.Description,
            IsActive: product.IsActive,
            BasePrice: basePrice,
            CostPrice: visibleTopCost,
            RollPrice: product.RollPrice,
            PackPrice: product.PackPrice,
            TaxRate: product.TaxRate,
            TotalQuantityOnHand: totalOnHand,
            TotalQuantityAvailable: totalAvail,
            TotalRetailValuation: visibleRetailVal,
            TotalCostValuation: visibleCostVal,
            Barcodes: barcodeList,
            StoreBreakdowns: storeBreakdowns,
            Batches: batchDtos,
            DeliveryHistory: deliveryDtos,
            RecentMovements: movementDtos,
            OtherMatchedProducts: otherMatches,
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 2. DEEP CUSTOMER 360° PROFILE (BY NAME, PHONE, EMAIL, LOYALTY CARD)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiCustomerDeepProfileDto> InspectCustomerDeepProfileAsync(
        string customerQuery,
        CancellationToken cancellationToken = default)
    {
        var q = (customerQuery ?? string.Empty).Trim();
        var qLower = q.ToLowerInvariant();

        var allCustomers = await SafeToListAsync(
            _customerRepository.GetQueryable()
                .Include(c => c.RegisteredStore)
                .Include(c => c.RegisteredByStaff)
                .Include(c => c.GiftCards)
                    .ThenInclude(g => g.IssuingStore),
            cancellationToken);

        var matched = string.IsNullOrWhiteSpace(qLower)
            ? allCustomers.OrderByDescending(c => c.PointsBalance).Take(10).ToList()
            : allCustomers.Where(c =>
                ($"{c.FirstName} {c.LastName}").Trim().ToLowerInvariant().Contains(qLower) ||
                (c.FirstName != null && c.FirstName.ToLowerInvariant().Contains(qLower)) ||
                (c.LastName != null && c.LastName.ToLowerInvariant().Contains(qLower)) ||
                (c.Phone != null && c.Phone.ToLowerInvariant().Contains(qLower)) ||
                (c.Email != null && c.Email.ToLowerInvariant().Contains(qLower)) ||
                (c.LoyaltyCardNo != null && c.LoyaltyCardNo.ToLowerInvariant().Contains(qLower)))
                .OrderByDescending(c => ($"{c.FirstName} {c.LastName}").Trim().Equals(q, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.IsActive)
                .ToList();

        if (matched.Count == 0)
        {
            var sampleNames = allCustomers.Take(8).Select(c => $"{c.FirstName} {c.LastName}".Trim()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            return new AiCustomerDeepProfileDto(
                Found: false, CustomerId: null, FullName: q, Phone: null, Email: null, LoyaltyCardNo: null,
                Tier: "", PointsBalance: 0, IsActive: false, IsIdentityVerified: false, RegistrationSource: "",
                RegisteredStoreName: null, LifetimeSpend: 0m, TotalTransactions: 0, AverageBasket: 0m,
                LinkedGiftCards: [], RecentPurchases: [], MatchingCustomers: sampleNames,
                Summary: $"No customer found matching **'{q}'**." +
                         (sampleNames.Count > 0 ? $" Registered customers include: {string.Join(", ", sampleNames)}." : ""));
        }

        var cust = matched[0];
        var fullName = $"{cust.FirstName} {cust.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(fullName)) fullName = cust.Email ?? cust.Phone ?? "Customer";

        var linkedCards = cust.GiftCards.Count > 0
            ? cust.GiftCards.ToList()
            : await SafeToListAsync(
                _giftCardRepository.GetQueryable()
                    .Include(g => g.IssuingStore)
                    .Where(g => g.CustomerId == cust.Id),
                cancellationToken);

        var cardDtos = linkedCards.Select(g => new AiCustomerGiftCardItemDto(
            g.CardNumber, g.Balance, g.InitialValue, g.IsActive, g.IssuingStore?.Name, g.ExpiresAt)).ToList();

        var txs = await SafeToListAsync(
            _transactionRepository.GetQueryable()
                .Include(t => t.Store)
                .Include(t => t.Cashier)
                .Include(t => t.Session)
                    .ThenInclude(s => s.Terminal)
                .Include(t => t.Payments)
                    .ThenInclude(p => p.GiftCard)
                .Include(t => t.Items)
                    .ThenInclude(i => i.Variant)
                        .ThenInclude(v => v!.Product)
                .Where(t => t.CustomerId == cust.Id)
                .OrderByDescending(t => t.CreatedAt)
                .Take(15),
            cancellationToken);

        var completedTxs = txs.Where(t => t.Status == TransactionStatus.Completed).ToList();
        var lifetimeSpend = completedTxs.Sum(t => t.GrandTotal);
        var avgBasket = completedTxs.Count > 0 ? Math.Round(lifetimeSpend / completedTxs.Count, 2) : 0m;

        var purchaseDtos = txs.Take(10).Select(t => new AiCustomerPurchaseDetailDto(
            ReceiptNumber: t.ReceiptNumber,
            StoreName: t.Store?.Name ?? "Store",
            CashierName: t.Cashier?.FullName ?? "Cashier",
            TerminalName: t.Session?.Terminal?.Label ?? t.Session?.Terminal?.TerminalCode ?? "POS",
            GrandTotal: t.GrandTotal,
            Status: t.Status.ToString(),
            PaymentMethods: t.Payments.Select(p =>
                p.GiftCard != null ? $"GiftCard #{p.GiftCard.CardNumber} (₦{p.Amount:N2})" : $"{p.Method} (₦{p.Amount:N2})").ToList(),
            ItemsSummary: t.Items.Where(i => !i.IsVoided).Take(5).Select(i =>
                $"{(i.ProductName ?? i.Variant?.Product?.Name ?? "Item")} x{i.Quantity:G29}").ToList(),
            CreatedAt: t.CreatedAt
        )).ToList();

        var regSource = cust.IsSelfRegistered
            ? "Self-Registered"
            : (cust.RegisteredByStaff != null ? $"Registered by {cust.RegisteredByStaff.FullName}" : "In-Store Registration");

        var otherMatches = matched.Skip(1).Take(5).Select(c => $"{c.FirstName} {c.LastName}".Trim()).ToList();

        var summary =
            $"**{fullName}** • Tier: **{cust.Tier}** • Points: **{cust.PointsBalance:N0} pts** • Loyalty Card: `{cust.LoyaltyCardNo ?? "N/A"}`\n" +
            $"• **Contact:** Phone `{cust.Phone ?? "N/A"}` • Email `{cust.Email ?? "N/A"}` • {regSource}" +
            (cust.RegisteredStore != null ? $" at **{cust.RegisteredStore.Name}**" : "") + ".\n" +
            $"• **Spending:** **₦{lifetimeSpend:N2}** across **{completedTxs.Count}** completed purchase(s) (Avg basket: ₦{avgBasket:N2}).\n" +
            $"• **Linked Gift Cards ({cardDtos.Count}):** " +
            (cardDtos.Count > 0
                ? string.Join(", ", cardDtos.Select(c => $"`{c.CardNumber}` (₦{c.Balance:N2}, {(c.IsActive ? "Active" : "Blocked")})"))
                : "None linked") + ".";

        return new AiCustomerDeepProfileDto(
            Found: true,
            CustomerId: cust.Id,
            FullName: fullName,
            Phone: cust.Phone,
            Email: cust.Email,
            LoyaltyCardNo: cust.LoyaltyCardNo,
            Tier: cust.Tier.ToString(),
            PointsBalance: cust.PointsBalance,
            IsActive: cust.IsActive,
            IsIdentityVerified: cust.IsIdentityVerified,
            RegistrationSource: regSource,
            RegisteredStoreName: cust.RegisteredStore?.Name,
            LifetimeSpend: lifetimeSpend,
            TotalTransactions: completedTxs.Count,
            AverageBasket: avgBasket,
            LinkedGiftCards: cardDtos,
            RecentPurchases: purchaseDtos,
            MatchingCustomers: otherMatches,
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 3. DEEP CATEGORIES & CATALOG BREAKDOWN
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiCategoryDeepReportDto> InspectCategoriesDeepAsync(
        string? categoryQuery = null,
        CancellationToken cancellationToken = default)
    {
        var qLower = (categoryQuery ?? string.Empty).Trim().ToLowerInvariant();
        var categories = await SafeToListAsync(_categoryRepository.GetQueryable().OrderBy(c => c.Name), cancellationToken);
        var products = await SafeToListAsync(
            _productRepository.GetQueryable().Include(p => p.Variants),
            cancellationToken);
        var inventories = await SafeToListAsync(_inventoryRepository.GetQueryable(), cancellationToken);

        var invByVariant = inventories.GroupBy(i => i.VariantId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.QuantityAvailable));

        var filteredCats = string.IsNullOrWhiteSpace(qLower)
            ? categories
            : categories.Where(c => c.Name.ToLowerInvariant().Contains(qLower)).ToList();

        var items = new List<AiCategoryDeepItemDto>();
        foreach (var cat in filteredCats)
        {
            var catProducts = products.Where(p => p.CategoryId == cat.Id && p.IsActive).ToList();
            var catVariants = catProducts.SelectMany(p => p.Variants).Where(v => v.IsActive).ToList();
            var units = catVariants.Sum(v => invByVariant.TryGetValue(v.Id, out var u) ? u : 0);
            var valuation = catVariants.Sum(v => (invByVariant.TryGetValue(v.Id, out var u) ? u : 0) * v.BasePrice);

            items.Add(new AiCategoryDeepItemDto(
                CategoryId: cat.Id,
                Name: cat.Name,
                ProductCount: catProducts.Count,
                ActiveVariantCount: catVariants.Count,
                TotalStockUnits: units,
                TotalRetailValuation: valuation,
                SampleProducts: catProducts.Take(6).Select(p => $"{p.Name} ({p.MasterSku})").ToList()
            ));
        }

        var totalProds = items.Sum(x => x.ProductCount);
        var totalUnits = items.Sum(x => x.TotalStockUnits);
        var summary = items.Count == 0
            ? (string.IsNullOrWhiteSpace(qLower) ? "No categories found yet." : $"No category matched '{categoryQuery}'.")
            : $"Found **{items.Count}** category(ies) covering **{totalProds}** active product(s) and **{totalUnits:N0}** stock units: " +
              string.Join("; ", items.Take(8).Select(c => $"**{c.Name}** ({c.ProductCount} products, {c.TotalStockUnits:N0} units, ₦{c.TotalRetailValuation:N2})")) + ".";

        return new AiCategoryDeepReportDto(items.Count, totalProds, totalUnits, items, summary);
    }

    // ═════════════════════════════════════════════════════════════════════
    // 4. BEST-SELLING STAFF LEADERBOARD
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiStaffLeaderboardReportDto> GetStaffPerformanceLeaderboardAsync(
        int lookbackDays = 30,
        string? storeOrStaffQuery = null,
        CancellationToken cancellationToken = default)
    {
        EnsureManagerOrAbove("Staff Performance Leaderboards");
        var days = Math.Clamp(lookbackDays <= 0 ? 30 : lookbackDays, 1, 3650);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var qLower = (storeOrStaffQuery ?? string.Empty).Trim().ToLowerInvariant();

        var staffList = await SafeToListAsync(
            _staffRepository.GetQueryable()
                .Include(s => s.Role)
                .Include(s => s.Store)
                .Where(s => s.IsActive),
            cancellationToken);

        var txs = await SafeToListAsync(
            _transactionRepository.GetQueryable()
                .Include(t => t.Store)
                .Include(t => t.Items)
                .Where(t => t.CreatedAt >= cutoff),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(qLower))
        {
            var matchedStaff = staffList.Where(s =>
                s.FullName.ToLowerInvariant().Contains(qLower) ||
                s.EmployeeNo.ToLowerInvariant().Contains(qLower) ||
                (s.Store != null && s.Store.Name.ToLowerInvariant().Contains(qLower))).ToList();
            if (matchedStaff.Count > 0) staffList = matchedStaff;
        }

        var txByCashier = txs.GroupBy(t => t.CashierId).ToDictionary(g => g.Key, g => g.ToList());

        var ranked = staffList.Select(s =>
        {
            var sTxs = txByCashier.TryGetValue(s.Id, out var list) ? list : [];
            var completed = sTxs.Where(t => t.Status == TransactionStatus.Completed && t.Type == TransactionType.Sale).ToList();
            var voids = sTxs.Count(t => t.Status == TransactionStatus.Voided || t.Type == TransactionType.Return || t.Type == TransactionType.Void);
            var revenue = completed.Sum(t => t.GrandTotal);
            var units = completed.SelectMany(t => t.Items).Where(i => !i.IsVoided).Sum(i => i.Quantity);
            var avg = completed.Count > 0 ? Math.Round(revenue / completed.Count, 2) : 0m;

            return (Staff: s, CompletedCount: completed.Count, Voids: voids, Units: units, Revenue: revenue, AvgBasket: avg);
        })
        .OrderByDescending(x => x.Revenue)
        .ThenByDescending(x => x.CompletedCount)
        .ThenBy(x => x.Staff.FullName)
        .ToList();

        var items = new List<AiStaffLeaderboardItemDto>();
        for (var i = 0; i < ranked.Count; i++)
        {
            var r = ranked[i];
            var badge = i == 0 && r.Revenue > 0
                ? "🏆 #1 Best-Selling Staff"
                : (r.CompletedCount > 0 ? $"Rank #{i + 1}" : "No Sales Yet");

            items.Add(new AiStaffLeaderboardItemDto(
                Rank: i + 1,
                StaffId: r.Staff.Id,
                FullName: r.Staff.FullName,
                EmployeeNo: r.Staff.EmployeeNo,
                RoleName: r.Staff.Role?.Name ?? "Staff",
                StoreName: r.Staff.Store?.Name ?? "All Stores",
                CompletedTransactions: r.CompletedCount,
                VoidedOrRefundedCount: r.Voids,
                TotalUnitsSold: r.Units,
                TotalRevenue: r.Revenue,
                AverageBasket: r.AvgBasket,
                PerformanceBadge: badge
            ));
        }

        var top = items.FirstOrDefault();
        var netRev = items.Sum(x => x.TotalRevenue);
        var netTx = items.Sum(x => x.CompletedTransactions);

        var summary = top != null && top.TotalRevenue > 0
            ? $"🏆 Best-selling staff over the last {days} days is **{top.FullName}** ({top.RoleName}, {top.StoreName}) with **₦{top.TotalRevenue:N2}** across **{top.CompletedTransactions}** sale(s) ({top.TotalUnitsSold:G29} units sold, Avg basket: ₦{top.AverageBasket:N2}). Network staff total: **₦{netRev:N2}** ({netTx} sales)."
            : $"Tracked **{items.Count}** active staff member(s) over the last {days} days, with **₦0.00** in completed sales recorded so far.";

        return new AiStaffLeaderboardReportDto(
            LookbackDays: days,
            StoreFilter: storeOrStaffQuery,
            TopSellerName: top?.FullName ?? "N/A",
            TopSellerRevenue: top?.TotalRevenue ?? 0m,
            NetworkRevenue: netRev,
            NetworkTransactions: netTx,
            Staff: items.Take(25).ToList(),
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 5. BEST-SELLING TERMINAL LEADERBOARD
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiTerminalLeaderboardReportDto> GetTerminalPerformanceLeaderboardAsync(
        int lookbackDays = 30,
        string? storeQuery = null,
        CancellationToken cancellationToken = default)
    {
        EnsureManagerOrAbove("Terminal Sales Leaderboards");
        var days = Math.Clamp(lookbackDays <= 0 ? 30 : lookbackDays, 1, 3650);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var qLower = (storeQuery ?? string.Empty).Trim().ToLowerInvariant();

        var terminals = await SafeToListAsync(
            _terminalRepository.GetQueryable()
                .Include(t => t.Store)
                .Include(t => t.TillSessions)
                    .ThenInclude(s => s.Staff),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(qLower))
        {
            terminals = terminals.Where(t =>
                (t.Store != null && t.Store.Name.ToLowerInvariant().Contains(qLower)) ||
                t.TerminalCode.ToLowerInvariant().Contains(qLower) ||
                (t.Label != null && t.Label.ToLowerInvariant().Contains(qLower))).ToList();
        }

        var txs = await SafeToListAsync(
            _transactionRepository.GetQueryable()
                .Include(t => t.Session)
                .Where(t => t.CreatedAt >= cutoff && t.Status == TransactionStatus.Completed && t.Type == TransactionType.Sale),
            cancellationToken);

        var txByTerminal = txs
            .Where(t => t.Session != null)
            .GroupBy(t => t.Session.TerminalId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ranked = terminals.Select(term =>
        {
            var termTxs = txByTerminal.TryGetValue(term.Id, out var list) ? list : [];
            var rev = termTxs.Sum(x => x.GrandTotal);
            var cnt = termTxs.Count;
            var avg = cnt > 0 ? Math.Round(rev / cnt, 2) : 0m;
            var openShift = term.TillSessions.FirstOrDefault(s => s.Status == SessionStatus.Open);

            return (Terminal: term, Revenue: rev, TxCount: cnt, AvgTicket: avg, ActiveCashier: openShift?.Staff?.FullName);
        })
        .OrderByDescending(x => x.Revenue)
        .ThenByDescending(x => x.TxCount)
        .ThenBy(x => x.Terminal.TerminalCode)
        .ToList();

        var items = new List<AiTerminalLeaderboardItemDto>();
        for (var i = 0; i < ranked.Count; i++)
        {
            var r = ranked[i];
            var label = string.IsNullOrWhiteSpace(r.Terminal.Label) ? r.Terminal.TerminalCode : r.Terminal.Label;
            var badge = i == 0 && r.Revenue > 0 ? "🏆 #1 Best-Selling Terminal" : r.Terminal.Status.ToString();

            items.Add(new AiTerminalLeaderboardItemDto(
                Rank: i + 1,
                TerminalId: r.Terminal.Id,
                TerminalCode: r.Terminal.TerminalCode,
                Label: label,
                StoreName: r.Terminal.Store?.Name ?? "Store",
                Status: r.Terminal.Status.ToString(),
                ActiveCashier: r.ActiveCashier,
                CompletedTransactions: r.TxCount,
                TotalRevenue: r.Revenue,
                AverageTicket: r.AvgTicket,
                LastPingAt: r.Terminal.LastPingAt,
                PerformanceBadge: badge
            ));
        }

        var top = items.FirstOrDefault();
        var onlineCount = items.Count(x => x.Status.Equals("Online", StringComparison.OrdinalIgnoreCase));

        var summary = top != null && top.TotalRevenue > 0
            ? $"🏆 Best-selling terminal over the last {days} days is **{top.Label}** (`{top.TerminalCode}`, {top.StoreName}) with **₦{top.TotalRevenue:N2}** across **{top.CompletedTransactions}** sale(s) (Avg ticket: ₦{top.AverageTicket:N2}). {onlineCount}/{items.Count} terminal(s) currently Online."
            : $"Found **{items.Count}** registered POS terminal(s) ({onlineCount} Online), with **₦0.00** in completed sales over the last {days} days.";

        return new AiTerminalLeaderboardReportDto(
            LookbackDays: days,
            StoreFilter: storeQuery,
            TopTerminalLabel: top?.Label ?? "N/A",
            TopTerminalRevenue: top?.TotalRevenue ?? 0m,
            OnlineTerminalsCount: onlineCount,
            TotalTerminalsCount: items.Count,
            Terminals: items,
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 6. DEEP TILL SESSIONS AUDIT (READ-ONLY)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiTillSessionDeepReportDto> InspectTillSessionsDeepAsync(
        string? filterQuery = null,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        EnsureManagerOrAbove("Till Session Cash Drawer & Variance Audits");
        var take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);
        var qLower = (filterQuery ?? string.Empty).Trim().ToLowerInvariant();

        var sessions = await SafeToListAsync(
            _tillSessionRepository.GetQueryable()
                .Include(s => s.Terminal)
                    .ThenInclude(t => t.Store)
                .Include(s => s.Staff)
                .Include(s => s.Transactions)
                .OrderByDescending(s => s.OpenedAt)
                .Take(100),
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(qLower))
        {
            if (qLower.Contains("open"))
                sessions = sessions.Where(s => s.Status == SessionStatus.Open).ToList();
            else if (qLower.Contains("closed"))
                sessions = sessions.Where(s => s.Status == SessionStatus.Closed).ToList();
            else if (qLower.Contains("variance") || qLower.Contains("discrepancy") || qLower.Contains("short"))
                sessions = sessions.Where(s => s.Variance.HasValue && s.Variance.Value != 0m).ToList();
            else
                sessions = sessions.Where(s =>
                    (s.Staff != null && s.Staff.FullName.ToLowerInvariant().Contains(qLower)) ||
                    (s.Terminal != null && ((s.Terminal.Label ?? "").ToLowerInvariant().Contains(qLower) || s.Terminal.TerminalCode.ToLowerInvariant().Contains(qLower))) ||
                    (s.Terminal?.Store != null && s.Terminal.Store.Name.ToLowerInvariant().Contains(qLower))).ToList();
        }

        var items = sessions.Take(take).Select(s =>
        {
            var completed = s.Transactions.Where(t => t.Status == TransactionStatus.Completed).ToList();
            return new AiTillSessionDeepItemDto(
                SessionId: s.Id,
                TerminalLabel: s.Terminal?.Label ?? s.Terminal?.TerminalCode ?? "Terminal",
                StoreName: s.Terminal?.Store?.Name ?? "Store",
                CashierName: s.Staff?.FullName ?? "Cashier",
                Status: s.Status.ToString(),
                OpeningFloat: s.OpeningFloat,
                SalesTotal: completed.Sum(t => t.GrandTotal),
                TransactionCount: completed.Count,
                ExpectedCash: s.ExpectedCash,
                ClosingCash: s.ClosingCash,
                Variance: s.Variance,
                OpenedAt: s.OpenedAt,
                ClosedAt: s.ClosedAt,
                Notes: s.Notes
            );
        }).ToList();

        var openCount = items.Count(x => x.Status.Equals("Open", StringComparison.OrdinalIgnoreCase));
        var discrepancyCount = items.Count(x => x.Variance.HasValue && x.Variance.Value != 0m);
        var totalVariance = items.Sum(x => x.Variance ?? 0m);

        var summary = items.Count == 0
            ? "No till sessions matched that filter."
            : $"Found **{items.Count}** till session(s) (**{openCount}** Open, **{discrepancyCount}** with cash variance, net variance: **₦{totalVariance:N2}**). " +
              string.Join("; ", items.Take(4).Select(x => $"{x.TerminalLabel} ({x.CashierName}): {x.Status}, Float ₦{x.OpeningFloat:N2}, Sales ₦{x.SalesTotal:N2}" + (x.Variance.HasValue && x.Variance != 0 ? $", Variance ₦{x.Variance:N2}" : ""))) + ".";

        return new AiTillSessionDeepReportDto(items.Count, openCount, discrepancyCount, totalVariance, items, summary);
    }

    // ═════════════════════════════════════════════════════════════════════
    // 7. PURCHASE & GIFT CARD FORENSICS (WHICH STAFF / CARD / REGISTERED VS ANONYMOUS)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiPurchaseForensicsReportDto> InspectPurchaseAndCardForensicsAsync(
        string? searchQuery = null,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);
        var qLower = (searchQuery ?? string.Empty).Trim().ToLowerInvariant();
        var records = new List<AiPurchaseForensicsItemDto>();

        var wantAnonymousOnly = qLower.Contains("anonymous") || qLower.Contains("walk-in") || qLower.Contains("walk in");
        var wantRegisteredOnly = qLower.Contains("registered") && !wantAnonymousOnly;
        var cleanFilter = wantAnonymousOnly || wantRegisteredOnly || qLower == "gift card" || qLower == "gift cards" || qLower == "card"
            ? string.Empty
            : qLower;

        // A) Sales Transactions with full Cashier, Terminal, Customer, Payments->GiftCard->Customer, and Line Items
        var txs = await SafeToListAsync(
            _transactionRepository.GetQueryable()
                .Include(t => t.Store)
                .Include(t => t.Cashier)
                .Include(t => t.Customer)
                .Include(t => t.Session)
                    .ThenInclude(s => s.Terminal)
                .Include(t => t.Payments)
                    .ThenInclude(p => p.GiftCard)
                        .ThenInclude(g => g!.Customer)
                .Include(t => t.Items)
                    .ThenInclude(i => i.Variant)
                        .ThenInclude(v => v!.Product)
                .OrderByDescending(t => t.CreatedAt)
                .Take(100),
            cancellationToken);

        foreach (var tx in txs)
        {
            var isRegistered = tx.Customer != null;
            var buyerName = isRegistered
                ? $"{tx.Customer!.FirstName} {tx.Customer.LastName}".Trim()
                : "Anonymous / Walk-in Shopper";

            var paymentDetails = tx.Payments.Select(p =>
            {
                if (p.GiftCard != null)
                {
                    var cardOwner = p.GiftCard.Customer != null
                        ? $"Registered: {p.GiftCard.Customer.FirstName} {p.GiftCard.Customer.LastName}".Trim()
                        : "Anonymous Card";
                    return $"GiftCard #{p.GiftCard.CardNumber} ({cardOwner}) — ₦{p.Amount:N2}";
                }
                return $"{p.Method} — ₦{p.Amount:N2}";
            }).ToList();

            var itemsSummary = tx.Items.Where(i => !i.IsVoided).Select(i =>
                $"{(i.ProductName ?? i.Variant?.Product?.Name ?? "Item")} x{i.Quantity:G29} (₦{i.LineTotal:N2})").ToList();

            var rec = new AiPurchaseForensicsItemDto(
                RecordType: "SaleTransaction",
                ReferenceNumber: tx.ReceiptNumber,
                StoreName: tx.Store?.Name ?? "Store",
                TerminalName: tx.Session?.Terminal?.Label ?? tx.Session?.Terminal?.TerminalCode ?? "POS",
                StaffName: tx.Cashier?.FullName ?? "Cashier",
                BuyerType: isRegistered ? "Registered Customer" : "Anonymous / Walk-in",
                BuyerName: buyerName,
                BuyerPhone: tx.Customer?.Phone,
                PaymentDetails: paymentDetails.Count > 0 ? paymentDetails : ["No payment recorded"],
                ItemsSummary: itemsSummary,
                Amount: tx.GrandTotal,
                StatusOrAction: $"{tx.Type} ({tx.Status})",
                Timestamp: tx.CreatedAt
            );

            if (MatchesForensicsFilter(rec, qLower, cleanFilter, wantAnonymousOnly, wantRegisteredOnly))
            {
                records.Add(rec);
            }
        }

        // B) Gift Card Activity Ledger (Redemptions, TopUps, Issues — showing Staff, Card #, Registered vs Anonymous)
        var gcTxs = await SafeToListAsync(
            _giftCardTxRepository.GetQueryable()
                .Include(g => g.GiftCard)
                    .ThenInclude(c => c.Customer)
                .Include(g => g.Staff)
                .Include(g => g.Store)
                .OrderByDescending(g => g.CreatedAt)
                .Take(100),
            cancellationToken);

        foreach (var gtx in gcTxs)
        {
            var cardOwner = gtx.GiftCard?.Customer;
            var isRegistered = cardOwner != null;
            var ownerName = isRegistered
                ? $"{cardOwner!.FirstName} {cardOwner.LastName}".Trim()
                : "Anonymous Cardholder";

            var rec = new AiPurchaseForensicsItemDto(
                RecordType: "GiftCardActivity",
                ReferenceNumber: gtx.GiftCard?.CardNumber ?? gtx.Reference ?? "GiftCard",
                StoreName: gtx.Store?.Name ?? "Store",
                TerminalName: "Card Ledger",
                StaffName: gtx.Staff?.FullName ?? "System / Staff",
                BuyerType: isRegistered ? "Registered Customer" : "Anonymous / Walk-in",
                BuyerName: ownerName,
                BuyerPhone: cardOwner?.Phone,
                PaymentDetails: [$"GiftCard #{gtx.GiftCard?.CardNumber} ({gtx.Method}) • Bal: ₦{gtx.BalanceBefore:N2} → ₦{gtx.BalanceAfter:N2}"],
                ItemsSummary: !string.IsNullOrWhiteSpace(gtx.Notes) ? [gtx.Notes!] : [$"Gift Card {gtx.Type}"],
                Amount: gtx.Amount,
                StatusOrAction: $"Card {gtx.Type}",
                Timestamp: gtx.CreatedAt
            );

            if (MatchesForensicsFilter(rec, qLower, cleanFilter, wantAnonymousOnly, wantRegisteredOnly))
            {
                records.Add(rec);
            }
        }

        var ordered = records.OrderByDescending(r => r.Timestamp).Take(take).ToList();
        var regCount = ordered.Count(r => r.BuyerType.StartsWith("Registered", StringComparison.OrdinalIgnoreCase));
        var anonCount = ordered.Count - regCount;
        var totalAmt = ordered.Sum(r => r.Amount);

        var summary = ordered.Count == 0
            ? "No purchase or gift card transactions matched that query."
            : $"Found **{ordered.Count}** purchase/card record(s) totaling **₦{totalAmt:N2}** (**{regCount}** Registered Customer, **{anonCount}** Anonymous/Walk-in):\n" +
              string.Join("\n", ordered.Take(6).Select(r =>
                  $"• `{r.ReferenceNumber}` ({r.StatusOrAction}) — **₦{r.Amount:N2}** • Buyer: **{r.BuyerName}** ({r.BuyerType}) • Staff: **{r.StaffName}** ({r.StoreName} / {r.TerminalName}) • {string.Join(", ", r.PaymentDetails)}"));

        return new AiPurchaseForensicsReportDto(ordered.Count, regCount, anonCount, totalAmt, ordered, summary);
    }

    private static bool MatchesForensicsFilter(
        AiPurchaseForensicsItemDto rec,
        string rawLower,
        string cleanFilter,
        bool wantAnonymousOnly,
        bool wantRegisteredOnly)
    {
        if (wantAnonymousOnly && !rec.BuyerType.StartsWith("Anonymous", StringComparison.OrdinalIgnoreCase))
            return false;
        if (wantRegisteredOnly && !rec.BuyerType.StartsWith("Registered", StringComparison.OrdinalIgnoreCase))
            return false;
        if ((rawLower.Contains("gift card") || rawLower.Contains("giftcard")) &&
            rec.RecordType != "GiftCardActivity" &&
            !rec.PaymentDetails.Any(p => p.Contains("GiftCard", StringComparison.OrdinalIgnoreCase)))
            return false;

        if (string.IsNullOrWhiteSpace(cleanFilter))
            return true;

        return rec.ReferenceNumber.ToLowerInvariant().Contains(cleanFilter) ||
               rec.StaffName.ToLowerInvariant().Contains(cleanFilter) ||
               rec.BuyerName.ToLowerInvariant().Contains(cleanFilter) ||
               rec.StoreName.ToLowerInvariant().Contains(cleanFilter) ||
               rec.TerminalName.ToLowerInvariant().Contains(cleanFilter) ||
               rec.PaymentDetails.Any(p => p.ToLowerInvariant().Contains(cleanFilter)) ||
               rec.ItemsSummary.Any(i => i.ToLowerInvariant().Contains(cleanFilter));
    }

    // ═════════════════════════════════════════════════════════════════════
    // 8. DEEP AUDIT LOGS ("WHO DID THIS?" WITH DECODED FIELD CHANGES)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiAuditLogDeepReportDto> InspectAuditLogsDeepAsync(
        string? searchQuery = null,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        EnsureManagerOrAbove("Security Audit Trail Inspection");
        var take = Math.Clamp(limit <= 0 ? 25 : limit, 1, 50);
        var qLower = (searchQuery ?? string.Empty).Trim().ToLowerInvariant();

        var logs = await SafeToListAsync(
            _auditLogRepository.GetQueryable()
                .Include(a => a.User)
                .Include(a => a.Store)
                .Include(a => a.Terminal)
                .OrderByDescending(a => a.CreatedAt)
                .Take(150),
            cancellationToken);

        var items = logs.Select(a => new AiAuditLogDeepItemDto(
            Id: a.Id,
            Action: a.Action.ToString(),
            EntityType: a.EntityType,
            EntityId: a.EntityId,
            ActorName: a.User?.FullName ?? "System / Unauthenticated",
            ActorEmail: a.User?.Email,
            StoreName: a.Store?.Name,
            TerminalName: a.Terminal?.Label ?? a.Terminal?.TerminalCode,
            RequestPath: a.RequestPath,
            IpAddress: a.IpAddress,
            ChangesSummary: FormatAuditChanges(a.Changes),
            CreatedAt: a.CreatedAt
        )).ToList();

        if (!string.IsNullOrWhiteSpace(qLower))
        {
            items = items.Where(a =>
                a.Action.ToLowerInvariant().Contains(qLower) ||
                a.EntityType.ToLowerInvariant().Contains(qLower) ||
                a.EntityId.ToLowerInvariant().Contains(qLower) ||
                a.ActorName.ToLowerInvariant().Contains(qLower) ||
                (a.ActorEmail != null && a.ActorEmail.ToLowerInvariant().Contains(qLower)) ||
                (a.StoreName != null && a.StoreName.ToLowerInvariant().Contains(qLower)) ||
                (a.RequestPath != null && a.RequestPath.ToLowerInvariant().Contains(qLower)) ||
                a.ChangesSummary.ToLowerInvariant().Contains(qLower)).ToList();
        }

        var top = items.Take(take).ToList();
        var summary = top.Count == 0
            ? "No audit log entries matched that query."
            : $"Found **{top.Count}** audit trail entry(ies):\n" +
              string.Join("\n", top.Take(8).Select(a =>
                  $"• **{a.Action} {a.EntityType}** (`{a.EntityId}`) by **{a.ActorName}**" +
                  (!string.IsNullOrWhiteSpace(a.StoreName) ? $" @ {a.StoreName}" : "") +
                  $" on {a.CreatedAt:MMM dd HH:mm}" +
                  (!string.IsNullOrWhiteSpace(a.ChangesSummary) ? $" — {a.ChangesSummary}" : "")));

        return new AiAuditLogDeepReportDto(top.Count, top, summary);
    }

    private static string FormatAuditChanges(JsonDocument? changesDoc)
    {
        if (changesDoc == null) return string.Empty;
        try
        {
            var root = changesDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return root.ToString();

            var parts = new List<string>();
            foreach (var prop in root.EnumerateObject().Take(4))
            {
                if (prop.Value.ValueKind == JsonValueKind.Object &&
                    prop.Value.TryGetProperty("old", out var oldEl) &&
                    prop.Value.TryGetProperty("new", out var newEl))
                {
                    parts.Add($"{prop.Name}: {oldEl} → {newEl}");
                }
                else
                {
                    var valStr = prop.Value.ToString();
                    if (valStr.Length > 60) valStr = valStr[..60] + "…";
                    parts.Add($"{prop.Name}={valStr}");
                }
            }
            return string.Join(", ", parts);
        }
        catch
        {
            return string.Empty;
        }
    }

    // ═════════════════════════════════════════════════════════════════════
    // 9. EXPIRING BATCHES & RECENT DELIVERIES INTELLIGENCE
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiExpiringAndDeliveryReportDto> InspectExpiringBatchesAndDeliveriesAsync(
        string? storeOrProductQuery = null,
        int expiringWithinDays = 60,
        CancellationToken cancellationToken = default)
    {
        var days = Math.Clamp(expiringWithinDays <= 0 ? 60 : expiringWithinDays, 1, 365);
        var qLower = (storeOrProductQuery ?? string.Empty).Trim().ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        var inventories = await SafeToListAsync(
            _inventoryRepository.GetQueryable()
                .Include(i => i.Store)
                .Include(i => i.Variant)
                    .ThenInclude(v => v.Product)
                .Include(i => i.Batches),
            cancellationToken);

        var allBatches = new List<AiExpiringBatchItemDto>();
        foreach (var inv in inventories)
        {
            var prodName = inv.Variant?.Product?.Name ?? inv.Variant?.Sku ?? "Product";
            var sku = inv.Variant?.Sku ?? "";
            var storeName = inv.Store?.Name ?? "Store";

            if (!string.IsNullOrWhiteSpace(qLower) &&
                !prodName.ToLowerInvariant().Contains(qLower) &&
                !sku.ToLowerInvariant().Contains(qLower) &&
                !storeName.ToLowerInvariant().Contains(qLower))
            {
                continue;
            }

            foreach (var b in inv.Batches.Where(x => x.QuantityAvailable > 0))
            {
                int? daysLeft = b.ExpiryDate.HasValue ? (int)Math.Floor((b.ExpiryDate.Value - now).TotalDays) : null;
                var status = !daysLeft.HasValue
                    ? "No Expiry"
                    : (daysLeft.Value < 0 ? "Expired" : (daysLeft.Value <= days ? "Expiring Soon" : "Fresh"));

                allBatches.Add(new AiExpiringBatchItemDto(
                    ProductName: prodName,
                    Sku: sku,
                    StoreName: storeName,
                    BatchNumber: b.BatchNumber,
                    QuantityAvailable: b.QuantityAvailable,
                    ExpiryDate: b.ExpiryDate,
                    DaysUntilExpiry: daysLeft,
                    Status: status
                ));
            }
        }

        var orderedBatches = allBatches
            .OrderBy(b => b.ExpiryDate ?? DateTimeOffset.MaxValue)
            .Take(25)
            .ToList();

        var expiredCount = allBatches.Count(b => b.Status == "Expired");
        var expiringSoonCount = allBatches.Count(b => b.Status == "Expiring Soon");

        // Recent deliveries (InventoryOrders)
        var orders = await SafeToListAsync(
            _orderRepository.GetQueryable()
                .Include(o => o.SourceStore)
                .Include(o => o.DestinationStore)
                .Include(o => o.ReceivedBy)
                .Include(o => o.Items)
                    .ThenInclude(it => it.Variant)
                        .ThenInclude(v => v.Product)
                .OrderByDescending(o => o.ReceivedAt ?? o.DispatchedAt ?? o.CreatedAt)
                .Take(20),
            cancellationToken);

        var deliveries = new List<AiProductDeliveryOriginDto>();
        foreach (var ord in orders)
        {
            var fromLabel = ord.SourceStore?.Name ?? (ord.Type == InventoryOrderType.HqToStore ? "Central HQ Warehouse" : "HQ");
            var toLabel = ord.DestinationStore?.Name ?? "Store";

            foreach (var it in ord.Items)
            {
                var pName = it.Variant?.Product?.Name ?? it.Variant?.Sku ?? "";
                if (!string.IsNullOrWhiteSpace(qLower) &&
                    !pName.ToLowerInvariant().Contains(qLower) &&
                    !toLabel.ToLowerInvariant().Contains(qLower) &&
                    !fromLabel.ToLowerInvariant().Contains(qLower) &&
                    !ord.OrderNumber.ToLowerInvariant().Contains(qLower))
                {
                    continue;
                }

                deliveries.Add(new AiProductDeliveryOriginDto(
                    OrderNumber: ord.OrderNumber,
                    TransferType: ord.Type.ToString(),
                    DeliveredFrom: fromLabel,
                    DeliveredTo: toLabel,
                    Status: ord.Status.ToString(),
                    QuantityOrdered: it.QuantityOrdered,
                    QuantityReceived: it.QuantityReceived,
                    BatchNumber: it.BatchNumber ?? pName,
                    ExpiryDate: it.ExpiryDate,
                    DriverName: ord.DriverName,
                    DriverPhone: ord.DriverPhone,
                    VehiclePlateNumber: ord.VehiclePlateNumber,
                    ReceivedByStaff: ord.ReceivedBy?.FullName,
                    DispatchedAt: ord.DispatchedAt,
                    ReceivedAt: ord.ReceivedAt,
                    CreatedAt: ord.CreatedAt
                ));
            }
        }

        var summary =
            $"Batch & Expiry Audit: checked **{allBatches.Count}** active batch(es) — **{expiredCount}** Expired, **{expiringSoonCount}** Expiring within {days} days. " +
            $"Found **{deliveries.Count}** recent delivery line(s).";

        return new AiExpiringAndDeliveryReportDto(
            ExpiredBatchCount: expiredCount,
            ExpiringSoonCount: expiringSoonCount,
            TotalBatchesChecked: allBatches.Count,
            RecentDeliveryCount: deliveries.Count,
            Batches: orderedBatches,
            RecentDeliveries: deliveries.Take(15).ToList(),
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 10. PROACTIVE MORNING BRIEFING & LOSS/ANOMALY ALERTS (WAVE A #2)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiDailyBriefingReportDto> GetProactiveDailyBriefingAsync(
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var isCashier = IsCashierOnly();
        var alerts = new List<AiDailyBriefingAlertDto>();

        // 1) Expiring within 14 days / Expired batches + Low-stock SKUs
        var inventories = await SafeToListAsync(
            _inventoryRepository.GetQueryable()
                .Include(i => i.Store)
                .Include(i => i.Variant)
                    .ThenInclude(v => v.Product)
                .Include(i => i.Batches),
            cancellationToken);

        var expiring14Count = 0;
        var expiredCount = 0;
        var lowStockCount = 0;

        foreach (var inv in inventories)
        {
            var threshold = inv.ReorderPoint > 0 ? inv.ReorderPoint : 15;
            if (inv.QuantityAvailable <= threshold)
                lowStockCount++;

            foreach (var b in inv.Batches.Where(x => x.QuantityAvailable > 0 && x.ExpiryDate.HasValue))
            {
                var daysLeft = (int)Math.Floor((b.ExpiryDate!.Value - now).TotalDays);
                if (daysLeft < 0) expiredCount++;
                else if (daysLeft <= 14) expiring14Count++;
            }
        }

        if (expiredCount > 0 || expiring14Count > 0)
        {
            alerts.Add(new AiDailyBriefingAlertDto(
                Category: "Expiry",
                Severity: expiredCount > 0 ? "Critical" : "Warning",
                Title: expiredCount > 0
                    ? $"{expiredCount} Expired & {expiring14Count} Expiring Batch(es) (<14d)"
                    : $"{expiring14Count} Batch(es) Expiring Within 14 Days",
                Detail: "Review dated inventory batches immediately to prevent shelf write-offs.",
                SuggestedPrompt: "Show expired and expiring soon product batches across all stores"
            ));
        }

        if (lowStockCount > 0)
        {
            alerts.Add(new AiDailyBriefingAlertDto(
                Category: "Stockout",
                Severity: lowStockCount >= 5 ? "Critical" : "Warning",
                Title: $"{lowStockCount} Low / At-Risk Stock SKU(s)",
                Detail: "Inventory fell at or below reorder thresholds — run ML.NET stockout forecast to draft a restock requisition.",
                SuggestedPrompt: "Run ML.NET stockout forecast and draft restock requisition"
            ));
        }

        // 2) Pending / In-Transit / Disputed Deliveries
        var pendingOrders = await SafeToListAsync(
            _orderRepository.GetQueryable()
                .Where(o => o.Status == InventoryOrderStatus.Dispatched ||
                            o.Status == InventoryOrderStatus.Disputed ||
                            o.Status == InventoryOrderStatus.Draft),
            cancellationToken);

        if (pendingOrders.Count > 0)
        {
            alerts.Add(new AiDailyBriefingAlertDto(
                Category: "Delivery",
                Severity: "Info",
                Title: $"{pendingOrders.Count} Pending / In-Transit Movement Order(s)",
                Detail: $"Active transfer orders awaiting dispatch, approval, or store receipt (e.g., {string.Join(", ", pendingOrders.Take(3).Select(o => o.OrderNumber))}).",
                SuggestedPrompt: "List inventory movement orders and their delivery status"
            ));
        }

        // 3) Financial & Loss Alerts (Manager+ only — hidden from Cashiers!)
        var cashVarianceCount = 0;
        var elevatedVoidStaffCount = 0;

        if (!isCashier)
        {
            var recentTills = await SafeToListAsync(
                _tillSessionRepository.GetQueryable()
                    .Include(s => s.Staff)
                    .Include(s => s.Terminal)
                    .Where(s => s.OpenedAt >= now.AddDays(-7)),
                cancellationToken);

            var varianceTills = recentTills.Where(s => s.Variance.HasValue && s.Variance.Value != 0m).ToList();
            cashVarianceCount = varianceTills.Count;

            if (cashVarianceCount > 0)
            {
                var netVar = varianceTills.Sum(s => s.Variance ?? 0m);
                alerts.Add(new AiDailyBriefingAlertDto(
                    Category: "CashVariance",
                    Severity: Math.Abs(netVar) >= 5000m ? "Critical" : "Warning",
                    Title: $"{cashVarianceCount} Till Session Cash Variance(s) (Net ₦{netVar:N2})",
                    Detail: "Cash drawer counted amounts differed from expected totals over the last 7 days.",
                    SuggestedPrompt: "Show till sessions with cash variance"
                ));
            }

            var recentVoids = await SafeToListAsync(
                _transactionRepository.GetQueryable()
                    .Include(t => t.Cashier)
                    .Where(t => t.CreatedAt >= now.AddDays(-7) &&
                                (t.Status == TransactionStatus.Voided || t.Type == TransactionType.Return || t.Type == TransactionType.Void)),
                cancellationToken);

            var voidGroups = recentVoids.GroupBy(t => t.CashierId).Where(g => g.Count() >= 3).ToList();
            elevatedVoidStaffCount = voidGroups.Count;

            if (elevatedVoidStaffCount > 0)
            {
                var topVoider = voidGroups.OrderByDescending(g => g.Count()).First();
                var staffName = topVoider.First().Cashier?.FullName ?? "Cashier";
                alerts.Add(new AiDailyBriefingAlertDto(
                    Category: "VoidAnomaly",
                    Severity: "Warning",
                    Title: $"Elevated Void/Return Activity ({elevatedVoidStaffCount} Staff)",
                    Detail: $"{staffName} recorded {topVoider.Count()} void/return transaction(s) in the last 7 days.",
                    SuggestedPrompt: "Who is our best selling staff and check voids over the last 7 days"
                ));
            }
        }

        var criticalCount = alerts.Count(a => a.Severity == "Critical");
        var roleScope = string.IsNullOrWhiteSpace(_tenantContext.SystemRole) ? "Staff" : _tenantContext.SystemRole;

        var summary = alerts.Count == 0
            ? $"☀️ **All Clear ({roleScope} Briefing):** Zero expired batches, zero low-stock emergencies, no stuck deliveries, and no cash variance alerts right now!"
            : $"☀️ **Daily Retail Briefing ({alerts.Count} Alert(s), {criticalCount} Critical):** " +
              string.Join(" • ", alerts.Select(a => $"**{a.Title}**"));

        return new AiDailyBriefingReportDto(
            GeneratedAt: now,
            RoleScope: roleScope,
            TotalAlerts: alerts.Count,
            CriticalAlerts: criticalCount,
            ExpiringWithin14DaysCount: expiring14Count + expiredCount,
            StockoutRiskCount: lowStockCount,
            PendingDeliveryCount: pendingOrders.Count,
            CashVarianceCount: cashVarianceCount,
            ElevatedVoidStaffCount: elevatedVoidStaffCount,
            Alerts: alerts,
            Summary: summary
        );
    }

    // ═════════════════════════════════════════════════════════════════════
    // 11. VISION INVOICE / WAYBILL / SHELF-TAG LINE MATCHER (WAVE B #1)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiInvoiceScanDraftResultDto> MatchExtractedInvoiceItemsAsync(
        string? supplierName,
        string? documentReference,
        string itemsJsonOrText,
        CancellationToken cancellationToken = default)
    {
        var parsedInputs = ParseExtractedInvoiceLines(itemsJsonOrText);
        var products = await SafeToListAsync(
            _productRepository.GetQueryable()
                .Include(p => p.Variants)
                    .ThenInclude(v => v.Barcodes),
            cancellationToken);

        var draftLines = new List<AiInvoiceLineDraftDto>();
        foreach (var item in parsedInputs)
        {
            var q = item.Name.Trim().ToLowerInvariant();
            var matchProd = products.FirstOrDefault(p =>
                p.Name.ToLowerInvariant().Contains(q) ||
                q.Contains(p.Name.ToLowerInvariant()) ||
                p.MasterSku.Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                p.Variants.Any(v =>
                    v.Sku.Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    v.Barcode.Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    v.Barcodes.Any(b => b.BarcodeValue.Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase))));

            var variant = matchProd?.Variants.FirstOrDefault(v => v.IsBaseUnit) ?? matchProd?.Variants.FirstOrDefault();
            var suggestedSell = item.SellingPrice
                ?? variant?.BasePrice
                ?? (item.UnitCost.HasValue ? Math.Round(item.UnitCost.Value * 1.15m, 2) : (decimal?)null);

            draftLines.Add(new AiInvoiceLineDraftDto(
                ExtractedName: item.Name.Trim(),
                MatchedProductName: matchProd?.Name,
                MatchedSku: variant?.Sku ?? matchProd?.MasterSku,
                MatchedVariantId: variant?.Id,
                ExistsInCatalog: matchProd != null,
                Quantity: item.Quantity > 0 ? item.Quantity : 1,
                UnitCost: item.UnitCost ?? variant?.CostPrice,
                SuggestedSellingPrice: suggestedSell,
                BatchNumber: item.BatchNumber,
                ExpiryDate: item.ExpiryDate,
                RecommendedAction: matchProd != null ? "AddStock" : "CreateProduct"
            ));
        }

        var matchedCount = draftLines.Count(l => l.ExistsInCatalog);
        var newCount = draftLines.Count - matchedCount;

        var summary = draftLines.Count == 0
            ? "I scanned the document but could not extract structured line items. Try a clearer photo or list the items."
            : $"📄 **Document Scan Ready**{(string.IsNullOrWhiteSpace(supplierName) ? "" : $" from **{supplierName}**")}{(string.IsNullOrWhiteSpace(documentReference) ? "" : $" (`{documentReference}`)")}: " +
              $"extracted **{draftLines.Count}** item line(s) — **{matchedCount}** matched to existing catalog SKUs (ready to receive stock) and **{newCount}** new product(s). Review each line below to confirm!";

        return new AiInvoiceScanDraftResultDto(
            SupplierName: supplierName,
            DocumentReference: documentReference,
            TotalLinesExtracted: draftLines.Count,
            MatchedCatalogCount: matchedCount,
            NewProductCount: newCount,
            Lines: draftLines,
            Summary: summary
        );
    }

    private sealed record RawInvoiceLine(string Name, int Quantity, decimal? UnitCost, decimal? SellingPrice, string? BatchNumber, string? ExpiryDate);

    private static List<RawInvoiceLine> ParseExtractedInvoiceLines(string raw)
    {
        var result = new List<RawInvoiceLine>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("["))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var name = TryGetJsonString(el, "name") ?? TryGetJsonString(el, "product") ?? TryGetJsonString(el, "item") ?? "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var qty = TryGetJsonInt(el, "quantity") ?? TryGetJsonInt(el, "qty") ?? 1;
                    var cost = TryGetJsonDecimal(el, "unitCost") ?? TryGetJsonDecimal(el, "cost") ?? TryGetJsonDecimal(el, "costPrice");
                    var sell = TryGetJsonDecimal(el, "sellingPrice") ?? TryGetJsonDecimal(el, "price");
                    var batch = TryGetJsonString(el, "batchNumber") ?? TryGetJsonString(el, "batch");
                    var exp = TryGetJsonString(el, "expiryDate") ?? TryGetJsonString(el, "expiry");
                    result.Add(new RawInvoiceLine(name, qty, cost, sell, batch, exp));
                }
                if (result.Count > 0) return result;
            }
            catch { }
        }

        // Fallback plain newline parser ("Fanta 50cl | 50 | 400")
        foreach (var line in trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(['|', ','], StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0])) continue;
            var qty = parts.Length > 1 && int.TryParse(parts[1], out var q) ? q : 1;
            var cost = parts.Length > 2 && decimal.TryParse(parts[2].Replace("₦", ""), out var c) ? c : (decimal?)null;
            result.Add(new RawInvoiceLine(parts[0], qty, cost, null, parts.Length > 3 ? parts[3] : null, parts.Length > 4 ? parts[4] : null));
        }

        return result;
    }

    private static string? TryGetJsonString(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                return p.Value.GetString();
        }
        return null;
    }

    private static int? TryGetJsonInt(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var n)) return n;
                if (p.Value.ValueKind == JsonValueKind.String && int.TryParse(p.Value.GetString(), out var ns)) return ns;
            }
        }
        return null;
    }

    private static decimal? TryGetJsonDecimal(JsonElement obj, string prop)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out var d)) return d;
                if (p.Value.ValueKind == JsonValueKind.String && decimal.TryParse(p.Value.GetString()?.Replace("₦", "").Replace(",", ""), out var ds)) return ds;
            }
        }
        return null;
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query.Provider is IAsyncQueryProvider ? await query.ToListAsync(cancellationToken) : query.ToList();
}
