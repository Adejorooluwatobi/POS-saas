using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using POS.AI.Models;
using POS.Application.Commands.Coupon.Create;
using POS.Application.Commands.Coupon.Delete;
using POS.Application.Commands.GiftCard.LinkCustomer;
using POS.Application.Commands.GiftCard.Transfer;
using POS.Application.Commands.InventoryOrder.Approve;
using POS.Application.Commands.InventoryOrder.Cancel;
using POS.Application.Commands.InventoryOrder.Create;
using POS.Application.Commands.InventoryOrder.Dispatch;
using POS.Application.Commands.InventoryOrder.Receive;
using POS.Application.Commands.Loyalty.UpdateLoyaltySettings;
using POS.Application.Commands.Promotion.Create;
using POS.Application.Commands.StockRequisition.Approve;
using POS.Application.Commands.StockRequisition.Cancel;
using POS.Application.Commands.StockRequisition.Create;
using POS.Application.Commands.StockRequisition.Reject;
using POS.Application.Commands.StockRequisition.Review;
using POS.Application.DTOs;
using POS.Application.DTOs.InventoryOrder;
using POS.Application.DTOs.StockRequisition;
using POS.Application.Queries.Loyalty.GetLoyaltySettings;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.AI.Agents.Tools;

public interface IMarketingAndSupplyChainAiTools : IPosAiToolModule
{
    Task<AiProductListReportDto> ListProductsAsync(string? searchQuery = null, CancellationToken cancellationToken = default);
    Task<AiCategoryListReportDto> ListCategoriesAsync(CancellationToken cancellationToken = default);
    Task<AiSoftDeactivateResultDto> SoftDeactivateCatalogItemAsync(AiSoftDeactivateRequestDto request, CancellationToken cancellationToken = default);

    Task<AiPromotionListReportDto> ListPromotionsAndCouponsAsync(CancellationToken cancellationToken = default);
    Task<AiCreatePromotionResultDto> InteractiveCreatePromotionAsync(AiCreatePromotionRequestDto request, CancellationToken cancellationToken = default);
    Task<AiCreateCouponResultDto> InteractiveCreateCouponAsync(AiCreateCouponRequestDto request, CancellationToken cancellationToken = default);
    Task<AiSoftDeactivateResultDto> SoftDeactivatePromotionOrCouponAsync(AiSoftDeactivateRequestDto request, CancellationToken cancellationToken = default);

    Task<AiLoyaltyOverviewDto> GetLoyaltyOverviewAsync(CancellationToken cancellationToken = default);
    Task<AiUpdateLoyaltySettingsResultDto> UpdateLoyaltySettingsAsync(AiUpdateLoyaltySettingsRequestDto request, CancellationToken cancellationToken = default);

    Task<AiStockRequisitionListDto> ListStockRequisitionsAsync(CancellationToken cancellationToken = default);
    Task<AiCreateStockRequisitionResultDto> InteractiveCreateStockRequisitionAsync(AiCreateStockRequisitionRequestDto request, CancellationToken cancellationToken = default);
    Task<AiRequisitionActionResultDto> ActOnStockRequisitionAsync(AiRequisitionActionRequestDto request, CancellationToken cancellationToken = default);

    Task<AiInventoryOrderListDto> ListInventoryOrdersAsync(CancellationToken cancellationToken = default);
    Task<AiCreateInventoryOrderResultDto> InteractiveCreateInventoryOrderAsync(AiCreateInventoryOrderRequestDto request, CancellationToken cancellationToken = default);
    Task<AiInventoryOrderActionResultDto> ActOnInventoryOrderAsync(AiInventoryOrderActionRequestDto request, CancellationToken cancellationToken = default);

    Task<AiGiftCardLinkResultDto> LinkOrUnlinkGiftCardCustomerAsync(AiGiftCardLinkRequestDto request, CancellationToken cancellationToken = default);
    Task<AiGiftCardTransferResultDto> TransferGiftCardBalanceAsync(AiGiftCardTransferRequestDto request, CancellationToken cancellationToken = default);
}

public class MarketingAndSupplyChainAiTools : IMarketingAndSupplyChainAiTools
{
    private readonly IMediator _mediator;
    private readonly IProductRepository _productRepository;
    private readonly IProductVariantRepository _variantRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly IStoreRepository _storeRepository;
    private readonly IPromotionRepository _promotionRepository;
    private readonly ICouponRepository _couponRepository;
    private readonly ILoyaltyLedgerRepository _loyaltyLedgerRepository;
    private readonly IStockRequisitionRepository _requisitionRepository;
    private readonly IInventoryOrderRepository _orderRepository;
    private readonly IGiftCardRepository _giftCardRepository;
    private readonly ICustomerRepository _customerRepository;
    private readonly ITenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;

    public string ModuleKey => "marketing-supply-chain";
    public string ModuleName => "Catalog, Promotions, Coupons, Loyalty, Supply Chain & Gift Card Extras";

    public MarketingAndSupplyChainAiTools(
        IMediator mediator,
        IProductRepository productRepository,
        IProductVariantRepository variantRepository,
        ICategoryRepository categoryRepository,
        IStoreRepository storeRepository,
        IPromotionRepository promotionRepository,
        ICouponRepository couponRepository,
        ILoyaltyLedgerRepository loyaltyLedgerRepository,
        IStockRequisitionRepository requisitionRepository,
        IInventoryOrderRepository orderRepository,
        IGiftCardRepository giftCardRepository,
        ICustomerRepository customerRepository,
        ITenantContext tenantContext,
        IUnitOfWork unitOfWork)
    {
        _mediator = mediator;
        _productRepository = productRepository;
        _variantRepository = variantRepository;
        _categoryRepository = categoryRepository;
        _storeRepository = storeRepository;
        _promotionRepository = promotionRepository;
        _couponRepository = couponRepository;
        _loyaltyLedgerRepository = loyaltyLedgerRepository;
        _requisitionRepository = requisitionRepository;
        _orderRepository = orderRepository;
        _giftCardRepository = giftCardRepository;
        _customerRepository = customerRepository;
        _tenantContext = tenantContext;
        _unitOfWork = unitOfWork;
    }

    public IReadOnlyList<AiToolCapabilityDto> GetCapabilities() =>
    [
        new(ModuleKey, ModuleName, "ListProducts", "Lists and searches live products, SKUs, categories, prices, and active status.", "Products", false),
        new(ModuleKey, ModuleName, "ListCategories", "Lists product categories.", "Categories", false),
        new(ModuleKey, ModuleName, "SoftDeactivateCatalogItem", "Soft-deactivates a product or category after confirmation.", "Products", true),
        new(ModuleKey, ModuleName, "ListPromotionsAndCoupons", "Lists promotions and coupon counts.", "Promotions", false),
        new(ModuleKey, ModuleName, "InteractiveCreatePromotion", "Creates percentage/fixed/BOGO promotions with slot-filling & confirmation.", "Promotions", true),
        new(ModuleKey, ModuleName, "InteractiveCreateCoupon", "Creates a coupon code under an existing promotion.", "Coupons", true),
        new(ModuleKey, ModuleName, "SoftDeactivatePromotionOrCoupon", "Soft-deactivates a promotion or coupon after confirmation.", "Promotions", true),
        new(ModuleKey, ModuleName, "GetLoyaltyOverview", "Reads loyalty program configuration and recent points ledger entries.", "Loyalty", false),
        new(ModuleKey, ModuleName, "UpdateLoyaltySettings", "Updates loyalty earn/redeem rules after confirmation.", "Loyalty", true),
        new(ModuleKey, ModuleName, "ListStockRequisitions", "Lists store stock requisitions and statuses.", "Supply Chain", false),
        new(ModuleKey, ModuleName, "InteractiveCreateStockRequisition", "Creates a stock requisition with slot-filling & inline form (store, product, quantity, notes).", "Supply Chain", true),
        new(ModuleKey, ModuleName, "ActOnStockRequisition", "Reviews, approves, rejects, or cancels a stock requisition after confirmation.", "Supply Chain", true),
        new(ModuleKey, ModuleName, "ListInventoryOrders", "Lists inventory transfer & movement orders.", "Supply Chain", false),
        new(ModuleKey, ModuleName, "InteractiveCreateInventoryOrder", "Creates a Movement / Inventory Order (HQ-to-Store or Store-to-Store) with slot-filling & inline form.", "Supply Chain", true),
        new(ModuleKey, ModuleName, "ActOnInventoryOrder", "Dispatches, receives, approves, or cancels an inventory order after confirmation.", "Supply Chain", true),
        new(ModuleKey, ModuleName, "LinkOrUnlinkGiftCardCustomer", "Links or unlinks a customer profile to/from a gift card after confirmation.", "Gift Cards", true),
        new(ModuleKey, ModuleName, "TransferGiftCardBalance", "Transfers stored balance between two gift cards after confirmation.", "Gift Cards", true)
    ];

    public IReadOnlyList<AIFunction> GetAiFunctions() =>
    [
        AIFunctionFactory.Create(ListProductsAsync, "ListProducts", "Lists or searches live products, SKUs, categories, and selling prices."),
        AIFunctionFactory.Create(ListCategoriesAsync, "ListCategories", "Lists all product categories."),
        AIFunctionFactory.Create(DeactivateCatalogToolAsync, "SoftDeactivateCatalogItem", "Prepares confirmation to soft-deactivate a Product or Category (never permanently deletes)."),
        AIFunctionFactory.Create(ListPromotionsAndCouponsAsync, "ListPromotionsAndCoupons", "Lists active and inactive promotions and linked coupons."),
        AIFunctionFactory.Create(CreatePromotionToolAsync, "InteractiveCreatePromotion", "Creates a new promotion (asks for Name and Value if missing)."),
        AIFunctionFactory.Create(CreateCouponToolAsync, "InteractiveCreateCoupon", "Creates a new coupon code under an existing promotion."),
        AIFunctionFactory.Create(DeactivatePromoToolAsync, "SoftDeactivatePromotionOrCoupon", "Prepares confirmation to soft-deactivate a Promotion or Coupon."),
        AIFunctionFactory.Create(GetLoyaltyOverviewAsync, "GetLoyaltyOverview", "Views loyalty program settings and recent customer points ledger."),
        AIFunctionFactory.Create(UpdateLoyaltyToolAsync, "UpdateLoyaltySettings", "Prepares confirmation to update loyalty program rules (enabled, earn rate, redeem rate, min points)."),
        AIFunctionFactory.Create(ListStockRequisitionsAsync, "ListStockRequisitions", "Lists stock requisitions across stores."),
        AIFunctionFactory.Create(CreateStockRequisitionToolAsync, "InteractiveCreateStockRequisition", "Creates a new stock requisition for a store (asks for Product and Quantity if missing via inline form)."),
        AIFunctionFactory.Create(ActOnRequisitionToolAsync, "ActOnStockRequisition", "Prepares confirmation to Review, Approve, Reject, or Cancel a stock requisition."),
        AIFunctionFactory.Create(ListInventoryOrdersAsync, "ListInventoryOrders", "Lists inventory movement/transfer orders."),
        AIFunctionFactory.Create(CreateInventoryOrderToolAsync, "InteractiveCreateInventoryOrder", "Creates a new Movement Order / Inventory Order (HQ-to-Store or Store-to-Store) for a destination store and product (asks for missing Quantity or details via inline form)."),
        AIFunctionFactory.Create(ActOnOrderToolAsync, "ActOnInventoryOrder", "Prepares confirmation to Dispatch, Receive, Approve, or Cancel an inventory order."),
        AIFunctionFactory.Create(LinkGiftCardToolAsync, "LinkOrUnlinkGiftCardCustomer", "Prepares confirmation to link a customer to a gift card or unlink the cardholder."),
        AIFunctionFactory.Create(TransferGiftCardToolAsync, "TransferGiftCardBalance", "Prepares confirmation to transfer balance from one gift card to another.")
    ];

    // ── Tool Wrappers ─────────────────────────────────────────────────────

    [Description("Prepares confirmation to soft-deactivate a Product or Category.")]
    private Task<AiSoftDeactivateResultDto> DeactivateCatalogToolAsync(
        [Description("EntityType: Product or Category")] string entityType,
        [Description("Product name/SKU or Category name")] string targetQuery,
        CancellationToken cancellationToken = default)
        => SoftDeactivateCatalogItemAsync(new AiSoftDeactivateRequestDto(entityType, targetQuery, CommitNow: false), cancellationToken);

    [Description("Creates a promotion or asks for missing Name and Value.")]
    private Task<AiCreatePromotionResultDto> CreatePromotionToolAsync(
        [Description("Promotion name, e.g. Weekend Flash Sale")] string? name = null,
        [Description("Type: Percent, Fixed, Bogo, Bundle, or FreeItem")] string? type = "Percent",
        [Description("Discount value (e.g. 15 for 15% or 2000 for ₦2,000)")] decimal? value = null,
        [Description("Optional promo code, e.g. SAVE15")] string? code = null,
        [Description("Optional minimum purchase amount")] decimal? minPurchase = null,
        [Description("Duration in days, default 30")] int? durationDays = 30,
        CancellationToken cancellationToken = default)
        => InteractiveCreatePromotionAsync(new AiCreatePromotionRequestDto(name, type, "Cart", value, code, minPurchase, durationDays, CommitNow: false), cancellationToken);

    [Description("Creates a coupon code under a promotion.")]
    private Task<AiCreateCouponResultDto> CreateCouponToolAsync(
        [Description("Existing promotion name or code")] string? promotionNameOrCode = null,
        [Description("New coupon code, e.g. VIP2026")] string? couponCode = null,
        [Description("Maximum total redemptions")] int maxUses = 50,
        CancellationToken cancellationToken = default)
        => InteractiveCreateCouponAsync(new AiCreateCouponRequestDto(promotionNameOrCode, couponCode, maxUses, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to soft-deactivate a Promotion or Coupon.")]
    private Task<AiSoftDeactivateResultDto> DeactivatePromoToolAsync(
        [Description("EntityType: Promotion or Coupon")] string entityType,
        [Description("Promotion name or Coupon code")] string targetQuery,
        CancellationToken cancellationToken = default)
        => SoftDeactivatePromotionOrCouponAsync(new AiSoftDeactivateRequestDto(entityType, targetQuery, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to update loyalty program settings.")]
    private Task<AiUpdateLoyaltySettingsResultDto> UpdateLoyaltyToolAsync(
        [Description("Enable or disable loyalty program")] bool? enabled = null,
        [Description("Naira spent per 1 loyalty point earned")] decimal? earnRate = null,
        [Description("Naira value per 1 loyalty point redeemed")] decimal? redeemRate = null,
        [Description("Minimum points required to redeem")] int? minRedemptionPoints = null,
        CancellationToken cancellationToken = default)
        => UpdateLoyaltySettingsAsync(new AiUpdateLoyaltySettingsRequestDto(enabled, earnRate, redeemRate, minRedemptionPoints, CommitNow: false), cancellationToken);

    [Description("Creates a new stock requisition or asks for missing Product/Quantity via inline form.")]
    private Task<AiCreateStockRequisitionResultDto> CreateStockRequisitionToolAsync(
        [Description("Optional requesting store branch name")] string? requestingStoreName = null,
        [Description("Product name or SKU to request")] string? productNameOrSku = null,
        [Description("Quantity of units to request")] int? quantity = null,
        [Description("Optional notes")] string? notes = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateStockRequisitionAsync(new AiCreateStockRequisitionRequestDto(
            RequestingStoreName: requestingStoreName,
            ProductNameOrSku: productNameOrSku,
            Quantity: quantity,
            Notes: notes,
            CommitNow: false), cancellationToken);

    [Description("Creates a new Movement Order / Inventory Order (HQ-to-Store or Store-to-Store) or opens the pre-filled inline form to collect missing Quantity/details.")]
    private Task<AiCreateInventoryOrderResultDto> CreateInventoryOrderToolAsync(
        [Description("Destination store branch name")] string? destinationStoreName = null,
        [Description("Product name or SKU to move/order")] string? productNameOrSku = null,
        [Description("Quantity of units to order/transfer")] int? quantity = null,
        [Description("Transfer type: HqToStore (default) or StoreToStore")] string? transferType = "HqToStore",
        [Description("Optional source store name (only for StoreToStore)")] string? sourceStoreName = null,
        [Description("Optional driver name")] string? driverName = null,
        [Description("Optional driver phone")] string? driverPhone = null,
        [Description("Optional vehicle plate number")] string? vehiclePlateNumber = null,
        [Description("Optional dispatch notes")] string? notes = null,
        CancellationToken cancellationToken = default)
        => InteractiveCreateInventoryOrderAsync(new AiCreateInventoryOrderRequestDto(
            TransferType: transferType,
            SourceStoreName: sourceStoreName,
            DestinationStoreName: destinationStoreName,
            ProductNameOrSku: productNameOrSku,
            Quantity: quantity,
            DriverName: driverName,
            DriverPhone: driverPhone,
            VehiclePlateNumber: vehiclePlateNumber,
            Notes: notes,
            CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to Review, Approve, Reject, or Cancel a stock requisition.")]
    private Task<AiRequisitionActionResultDto> ActOnRequisitionToolAsync(
        [Description("Requisition number or ID")] string requisitionNumberOrId,
        [Description("Action: Review, Approve, Reject, or Cancel")] string action = "Approve",
        [Description("Optional reason (required for Reject)")] string? reason = null,
        CancellationToken cancellationToken = default)
        => ActOnStockRequisitionAsync(new AiRequisitionActionRequestDto(requisitionNumberOrId, action, reason, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to Dispatch, Receive, Approve, or Cancel an inventory order.")]
    private Task<AiInventoryOrderActionResultDto> ActOnOrderToolAsync(
        [Description("Order number or ID")] string orderNumberOrId,
        [Description("Action: Dispatch, Receive, Approve, or Cancel")] string action = "Dispatch",
        [Description("Optional notes")] string? notes = null,
        CancellationToken cancellationToken = default)
        => ActOnInventoryOrderAsync(new AiInventoryOrderActionRequestDto(orderNumberOrId, action, notes, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to link or unlink a customer on a gift card.")]
    private Task<AiGiftCardLinkResultDto> LinkGiftCardToolAsync(
        [Description("Gift card number")] string cardNumber,
        [Description("Customer name, phone, or email (leave empty when unlinking)")] string? customerQuery = null,
        [Description("Set true to unlink the cardholder")] bool unlink = false,
        CancellationToken cancellationToken = default)
        => LinkOrUnlinkGiftCardCustomerAsync(new AiGiftCardLinkRequestDto(cardNumber, customerQuery, unlink, CommitNow: false), cancellationToken);

    [Description("Prepares confirmation to transfer balance between two gift cards.")]
    private Task<AiGiftCardTransferResultDto> TransferGiftCardToolAsync(
        [Description("Source gift card number")] string sourceCardNumber,
        [Description("Destination gift card number")] string destinationCardNumber,
        [Description("Amount in Naira to transfer")] decimal amount,
        CancellationToken cancellationToken = default)
        => TransferGiftCardBalanceAsync(new AiGiftCardTransferRequestDto(sourceCardNumber, destinationCardNumber, amount, CommitNow: false), cancellationToken);

    // ═════════════════════════════════════════════════════════════════════
    // 1. CATALOG LISTING & SOFT DEACTIVATE
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiProductListReportDto> ListProductsAsync(string? searchQuery = null, CancellationToken cancellationToken = default)
    {
        var query = _productRepository.GetQueryable()
            .Include(p => p.Category)
            .Include(p => p.Variants)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim().ToLowerInvariant();
            query = query.Where(p =>
                p.Name.ToLower().Contains(q) ||
                p.MasterSku.ToLower().Contains(q) ||
                (p.Category != null && p.Category.Name.ToLower().Contains(q)));
        }

        var list = await SafeToListAsync(query.OrderBy(p => p.Name).Take(50), cancellationToken);
        var items = list.Select(p => new AiProductListItemDto(
            p.Id, p.Name, p.MasterSku, p.Category?.Name ?? "Uncategorized",
            p.Variants.FirstOrDefault()?.BasePrice ?? 0m, p.IsActive)).ToList();

        var active = items.Count(i => i.IsActive);
        var summary = items.Count == 0
            ? "No products matched in your catalog."
            : $"Found {items.Count} product(s) ({active} active): {string.Join("; ", items.Take(8).Select(p => $"{p.Name} [{p.MasterSku}] @ ₦{p.BasePrice:N2} ({p.CategoryName})"))}.";

        return new AiProductListReportDto(items.Count, active, items, summary);
    }

    public async Task<AiCategoryListReportDto> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var list = await SafeToListAsync(_categoryRepository.GetQueryable().OrderBy(c => c.Name).Take(50), cancellationToken);
        var items = list.Select(c => new AiCategoryListItemDto(c.Id, c.Name, c.Slug, c.IsActive)).ToList();
        var summary = items.Count == 0
            ? "No product categories found yet."
            : $"Found {items.Count} category(ies): {string.Join(", ", items.Select(c => c.Name))}.";
        return new AiCategoryListReportDto(items.Count, items, summary);
    }

    public async Task<AiSoftDeactivateResultDto> SoftDeactivateCatalogItemAsync(
        AiSoftDeactivateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("deactivate catalog items");
        var isCategory = request.EntityType.Equals("Category", StringComparison.OrdinalIgnoreCase);
        var q = (request.TargetQuery ?? string.Empty).Trim().ToLowerInvariant();

        if (isCategory)
        {
            var cats = await SafeToListAsync(_categoryRepository.GetQueryable(), cancellationToken);
            var cat = cats.FirstOrDefault(c => c.Name.ToLowerInvariant().Contains(q) || c.Slug.ToLowerInvariant().Equals(q));
            if (cat == null)
                return new AiSoftDeactivateResultDto("Category", null, request.TargetQuery, false, $"No category matched '{request.TargetQuery}'.");

            if (request.CommitNow)
            {
                cat.IsActive = false;
                _categoryRepository.Update(cat);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return new AiSoftDeactivateResultDto("Category", cat.Id, cat.Name, true, $"Soft-deactivated category **{cat.Name}**.");
            }
            return new AiSoftDeactivateResultDto("Category", cat.Id, cat.Name, false, $"Ready to soft-deactivate category **{cat.Name}**. Click Confirm Deactivate below.");
        }
        else
        {
            var prods = await SafeToListAsync(_productRepository.GetQueryable(), cancellationToken);
            var prod = prods.FirstOrDefault(p => p.Name.ToLowerInvariant().Contains(q) || p.MasterSku.ToLowerInvariant().Equals(q));
            if (prod == null)
                return new AiSoftDeactivateResultDto("Product", null, request.TargetQuery, false, $"No product matched '{request.TargetQuery}'.");

            if (request.CommitNow)
            {
                prod.IsActive = false;
                _productRepository.Update(prod);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return new AiSoftDeactivateResultDto("Product", prod.Id, prod.Name, true, $"Soft-deactivated product **{prod.Name}** (`{prod.MasterSku}`).");
            }
            return new AiSoftDeactivateResultDto("Product", prod.Id, prod.Name, false, $"Ready to soft-deactivate product **{prod.Name}** (`{prod.MasterSku}`). Click Confirm Deactivate below.");
        }
    }

    // ═════════════════════════════════════════════════════════════════════
    // 2. PROMOTIONS & COUPONS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiPromotionListReportDto> ListPromotionsAndCouponsAsync(CancellationToken cancellationToken = default)
    {
        var list = await SafeToListAsync(
            _promotionRepository.GetQueryable().Include(p => p.Coupons).OrderByDescending(p => p.CreatedAt).Take(40),
            cancellationToken);

        var items = list.Select(p => new AiPromotionItemDto(
            p.Id, p.Name, p.Type.ToString(), p.Scope.ToString(), p.Value, p.Code,
            p.IsActive, p.StartsAt, p.EndsAt, p.Coupons.Count)).ToList();

        var active = items.Count(x => x.IsActive);
        var summary = items.Count == 0
            ? "No promotions configured yet."
            : $"Found {items.Count} promotion(s) ({active} active): {string.Join("; ", items.Take(6).Select(p => $"{p.Name} ({p.Type} {p.Value}, Code: {p.Code ?? "Auto"})"))}.";

        return new AiPromotionListReportDto(items.Count, active, items, summary);
    }

    public async Task<AiCreatePromotionResultDto> InteractiveCreatePromotionAsync(
        AiCreatePromotionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("create promotions");

        var name = request.Name?.Trim();
        var promoType = ParsePromotionType(request.Type);
        var scope = ParsePromotionScope(request.Scope);

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(name)) missing.Add("Promotion Name");
        if (!request.Value.HasValue || request.Value.Value <= 0m) missing.Add("Discount Value");

        if (missing.Count > 0)
        {
            return new AiCreatePromotionResultDto(
                false, false, missing, null, name, promoType.ToString(), scope.ToString(), request.Value, request.Code,
                $"To create a promotion, please provide: {string.Join(", ", missing)} (e.g., \"Weekend 15% Off, 15%, code WEEKEND15\").");
        }

        if (!request.CommitNow)
        {
            var valText = promoType == PromotionType.Percent ? $"{request.Value:N0}%" : $"₦{request.Value:N2}";
            return new AiCreatePromotionResultDto(
                true, false, [], null, name, promoType.ToString(), scope.ToString(), request.Value, request.Code?.Trim().ToUpperInvariant(),
                $"Ready to create promotion **{name}** ({valText} off, Code: `{request.Code?.Trim().ToUpperInvariant() ?? "AUTO"}`). Click Confirm & Create Promotion below.");
        }

        var now = DateTimeOffset.UtcNow;
        var days = Math.Clamp(request.DurationDays ?? 30, 1, 365);
        var created = await _mediator.Send(new CreatePromotionCommand(new CreatePromotionDto
        {
            Name = name!,
            Type = promoType,
            Scope = scope,
            Value = request.Value!.Value,
            Code = string.IsNullOrWhiteSpace(request.Code) ? null : request.Code.Trim().ToUpperInvariant(),
            StoreId = request.StoreId,
            MinPurchase = request.MinPurchase,
            StartsAt = now,
            EndsAt = now.AddDays(days)
        }), cancellationToken);

        return new AiCreatePromotionResultDto(
            true, true, [], created.Id, created.Name, created.Type.ToString(), created.Scope.ToString(), created.Value, created.Code,
            $"Created promotion **{created.Name}** (Type: {created.Type}, Value: {created.Value}, Active for {days} days).");
    }

    public async Task<AiCreateCouponResultDto> InteractiveCreateCouponAsync(
        AiCreateCouponRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("create coupons");

        var promos = await SafeToListAsync(_promotionRepository.GetQueryable().Where(p => p.IsActive).OrderBy(p => p.Name), cancellationToken);
        var availablePromos = promos.Select(p => p.Name).ToList();

        var code = request.CouponCode?.Trim().ToUpperInvariant();
        var promoQ = (request.PromotionNameOrCode ?? string.Empty).Trim().ToLowerInvariant();
        var promo = string.IsNullOrWhiteSpace(promoQ)
            ? promos.FirstOrDefault()
            : promos.FirstOrDefault(p => p.Name.ToLowerInvariant().Contains(promoQ) || (p.Code != null && p.Code.ToLowerInvariant().Equals(promoQ)));

        if (string.IsNullOrWhiteSpace(code) || promo == null)
        {
            var reason = promo == null
                ? "Could not find a matching active promotion. Please select a promotion or create one first."
                : "Please provide a coupon code (e.g. `VIP2026`) and optional Max Uses below.";
            return new AiCreateCouponResultDto(false, false, null, promo?.Name ?? request.PromotionNameOrCode, code, request.MaxUses, reason, availablePromos);
        }

        if (!request.CommitNow)
        {
            return new AiCreateCouponResultDto(true, false, null, promo.Name, code, request.MaxUses, $"Ready to create coupon **`{code}`** under promotion **{promo.Name}** (Max uses: {request.MaxUses}). Click Confirm below.", availablePromos);
        }

        var created = await _mediator.Send(new CreateCouponCommand(promo.Id, new CreateCouponDto
        {
            Code = code,
            MaxUses = Math.Max(1, request.MaxUses),
            SingleUsePerCustomer = request.SingleUsePerCustomer,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(Math.Clamp(request.ExpiryDays ?? 30, 1, 365))
        }), cancellationToken);

        return new AiCreateCouponResultDto(true, true, created.Id, promo.Name, created.Code, created.MaxUses, $"Created coupon **`{created.Code}`** under promotion **{promo.Name}** (Max uses: {created.MaxUses}).", availablePromos);
    }

    public async Task<AiSoftDeactivateResultDto> SoftDeactivatePromotionOrCouponAsync(
        AiSoftDeactivateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("deactivate promotions or coupons");
        var isCoupon = request.EntityType.Equals("Coupon", StringComparison.OrdinalIgnoreCase);
        var q = (request.TargetQuery ?? string.Empty).Trim().ToLowerInvariant();

        if (isCoupon)
        {
            var coupons = await SafeToListAsync(_couponRepository.GetQueryable(), cancellationToken);
            var match = coupons.FirstOrDefault(c => c.Code.ToLowerInvariant().Equals(q) || c.Code.ToLowerInvariant().Contains(q));
            if (match == null)
                return new AiSoftDeactivateResultDto("Coupon", null, request.TargetQuery, false, $"No coupon matched '{request.TargetQuery}'.");

            if (request.CommitNow)
            {
                await _mediator.Send(new DeleteCouponCommand(match.Id), cancellationToken);
                return new AiSoftDeactivateResultDto("Coupon", match.Id, match.Code, true, $"Soft-deactivated coupon **`{match.Code}`**.");
            }
            return new AiSoftDeactivateResultDto("Coupon", match.Id, match.Code, false, $"Ready to soft-deactivate coupon **`{match.Code}`**. Click Confirm Deactivate below.");
        }
        else
        {
            var promos = await SafeToListAsync(_promotionRepository.GetQueryable(), cancellationToken);
            var match = promos.FirstOrDefault(p => p.Name.ToLowerInvariant().Contains(q) || (p.Code != null && p.Code.ToLowerInvariant().Equals(q)));
            if (match == null)
                return new AiSoftDeactivateResultDto("Promotion", null, request.TargetQuery, false, $"No promotion matched '{request.TargetQuery}'.");

            if (request.CommitNow)
            {
                match.IsActive = false;
                _promotionRepository.Update(match);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return new AiSoftDeactivateResultDto("Promotion", match.Id, match.Name, true, $"Soft-deactivated promotion **{match.Name}**.");
            }
            return new AiSoftDeactivateResultDto("Promotion", match.Id, match.Name, false, $"Ready to soft-deactivate promotion **{match.Name}**. Click Confirm Deactivate below.");
        }
    }

    // ═════════════════════════════════════════════════════════════════════
    // 3. LOYALTY PROGRAM
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiLoyaltyOverviewDto> GetLoyaltyOverviewAsync(CancellationToken cancellationToken = default)
    {
        LoyaltySettingsDto settings;
        try
        {
            settings = await _mediator.Send(new GetLoyaltySettingsQuery(_tenantContext.TenantId), cancellationToken);
        }
        catch
        {
            settings = new LoyaltySettingsDto();
        }

        var entries = await SafeToListAsync(
            _loyaltyLedgerRepository.GetQueryable()
                .Include(l => l.Customer)
                .OrderByDescending(l => l.CreatedAt)
                .Take(15),
            cancellationToken);

        var items = entries.Select(l => new AiLoyaltyLedgerItemDto(
            l.Id,
            l.Customer != null ? $"{l.Customer.FirstName} {l.Customer.LastName}".Trim() : "Customer",
            l.Delta, l.BalanceAfter, l.Reason ?? "Activity", l.CreatedAt)).ToList();

        var summary =
            $"Loyalty Program is {(settings.LoyaltyProgramEnabled ? "ENABLED" : "DISABLED")}: Earn 1 pt per ₦{settings.LoyaltyPointsEarnRate:N0} spent, Redeem at ₦{settings.LoyaltyPointRedeemRate:N2}/pt (Min {settings.LoyaltyMinRedemptionPoints} pts). {items.Count} recent ledger entry(ies).";

        return new AiLoyaltyOverviewDto(
            settings.LoyaltyProgramEnabled, settings.LoyaltyPointsEarnRate,
            settings.LoyaltyPointRedeemRate, settings.LoyaltyMinRedemptionPoints,
            items.Count, items, summary);
    }

    public async Task<AiUpdateLoyaltySettingsResultDto> UpdateLoyaltySettingsAsync(
        AiUpdateLoyaltySettingsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("update loyalty program settings");

        LoyaltySettingsDto current;
        try
        {
            current = await _mediator.Send(new GetLoyaltySettingsQuery(_tenantContext.TenantId), cancellationToken);
        }
        catch
        {
            current = new LoyaltySettingsDto();
        }

        var enabled = request.Enabled ?? current.LoyaltyProgramEnabled;
        var earnRate = request.EarnRate ?? current.LoyaltyPointsEarnRate;
        var redeemRate = request.RedeemRate ?? current.LoyaltyPointRedeemRate;
        var minPts = request.MinRedemptionPoints ?? current.LoyaltyMinRedemptionPoints;

        if (!request.CommitNow)
        {
            return new AiUpdateLoyaltySettingsResultDto(
                enabled, earnRate, redeemRate, minPts, false,
                $"Ready to update Loyalty Settings → {(enabled ? "Enabled" : "Disabled")}, Earn 1 pt/₦{earnRate:N0}, Redeem ₦{redeemRate:N2}/pt, Min {minPts} pts. Click Confirm Update below.");
        }

        var updated = await _mediator.Send(new UpdateLoyaltySettingsCommand(new LoyaltySettingsDto
        {
            LoyaltyProgramEnabled = enabled,
            LoyaltyPointsEarnRate = earnRate,
            LoyaltyPointRedeemRate = redeemRate,
            LoyaltyMinRedemptionPoints = minPts
        }), cancellationToken);

        return new AiUpdateLoyaltySettingsResultDto(
            updated.LoyaltyProgramEnabled, updated.LoyaltyPointsEarnRate,
            updated.LoyaltyPointRedeemRate, updated.LoyaltyMinRedemptionPoints, true,
            $"Updated Loyalty Program settings successfully.");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 4. STOCK REQUISITIONS & INVENTORY ORDERS
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiStockRequisitionListDto> ListStockRequisitionsAsync(CancellationToken cancellationToken = default)
    {
        var list = await SafeToListAsync(
            _requisitionRepository.GetQueryable()
                .Include(r => r.RequestingStore)
                .Include(r => r.Items)
                .OrderByDescending(r => r.CreatedAt)
                .Take(30),
            cancellationToken);

        var items = list.Select(r => new AiStockRequisitionItemSummaryDto(
            r.Id, r.RequisitionNumber, r.RequestingStore?.Name ?? "Store", r.Status.ToString(), r.Items.Count, r.CreatedAt)).ToList();

        var summary = items.Count == 0
            ? "No stock requisitions found."
            : $"Found {items.Count} stock requisition(s): {string.Join("; ", items.Take(6).Select(r => $"{r.RequisitionNumber} ({r.StoreName}, {r.Status}, {r.ItemCount} items)"))}.";

        return new AiStockRequisitionListDto(items.Count, items, summary);
    }

    public async Task<AiCreateStockRequisitionResultDto> InteractiveCreateStockRequisitionAsync(
        AiCreateStockRequisitionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("create stock requisitions");

        var stores = await SafeToListAsync(_storeRepository.GetQueryable().Where(s => s.IsActive).OrderBy(s => s.Name), cancellationToken);
        var variants = await SafeToListAsync(
            _variantRepository.GetQueryable().Include(v => v.Product).Where(v => v.IsActive).OrderBy(v => v.Product.Name).Take(50),
            cancellationToken);

        var availableStores = stores.Select(s => s.Name).ToList();
        var availableProducts = variants.Select(v => $"{v.Product.Name} ({v.Sku})").ToList();

        var resolvedStore = ResolveStore(stores, request.RequestingStoreId, request.RequestingStoreName);
        var resolvedVariant = ResolveVariant(variants, request.ProductNameOrSku);

        var missing = new List<string>();
        if (resolvedStore == null) missing.Add("Requesting Store");
        if (resolvedVariant == null) missing.Add("Product / SKU");
        if (!request.Quantity.HasValue || request.Quantity.Value <= 0) missing.Add("Quantity");

        if (missing.Count > 0)
        {
            var foundInfo = new List<string>();
            if (resolvedStore != null) foundInfo.Add($"Store: **{resolvedStore.Name}**");
            if (resolvedVariant != null) foundInfo.Add($"Product: **{resolvedVariant.Product.Name}** (`{resolvedVariant.Sku}`)");

            var prefix = foundInfo.Count > 0 ? $"I found {string.Join(" and ", foundInfo)}. " : string.Empty;
            return new AiCreateStockRequisitionResultDto(
                IsComplete: false,
                WasCreated: false,
                MissingFields: missing,
                RequisitionId: null,
                RequisitionNumber: null,
                RequestingStoreId: resolvedStore?.Id,
                RequestingStoreName: resolvedStore?.Name,
                VariantId: resolvedVariant?.Id,
                ProductName: resolvedVariant?.Product.Name ?? request.ProductNameOrSku,
                ProductSku: resolvedVariant?.Sku,
                Quantity: request.Quantity,
                Notes: request.Notes,
                AvailableStores: availableStores,
                AvailableProducts: availableProducts,
                PromptQuestionOrSummary: $"{prefix}To create this stock requisition, please provide: **{string.Join(", ", missing)}**. You can reply in chat or fill in the quick form below.");
        }

        if (!request.CommitNow)
        {
            return new AiCreateStockRequisitionResultDto(
                IsComplete: true,
                WasCreated: false,
                MissingFields: [],
                RequisitionId: null,
                RequisitionNumber: null,
                RequestingStoreId: resolvedStore!.Id,
                RequestingStoreName: resolvedStore.Name,
                VariantId: resolvedVariant!.Id,
                ProductName: resolvedVariant.Product.Name,
                ProductSku: resolvedVariant.Sku,
                Quantity: request.Quantity,
                Notes: request.Notes,
                AvailableStores: availableStores,
                AvailableProducts: availableProducts,
                PromptQuestionOrSummary: $"Ready to submit Stock Requisition for **{request.Quantity} unit(s)** of **{resolvedVariant.Product.Name}** (`{resolvedVariant.Sku}`) to **{resolvedStore.Name}**. Click **Confirm & Create Requisition** below.");
        }

        var created = await _mediator.Send(new CreateStockRequisitionCommand(new CreateStockRequisitionDto
        {
            RequestingStoreId = resolvedStore!.Id,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? "Created via RetailOS AI Agent" : request.Notes.Trim(),
            Items =
            [
                new CreateStockRequisitionItemDto
                {
                    VariantId = resolvedVariant!.Id,
                    QuantityRequested = request.Quantity!.Value
                }
            ]
        }), cancellationToken);

        return new AiCreateStockRequisitionResultDto(
            IsComplete: true,
            WasCreated: true,
            MissingFields: [],
            RequisitionId: created.Id,
            RequisitionNumber: created.RequisitionNumber,
            RequestingStoreId: resolvedStore.Id,
            RequestingStoreName: resolvedStore.Name,
            VariantId: resolvedVariant.Id,
            ProductName: resolvedVariant.Product.Name,
            ProductSku: resolvedVariant.Sku,
            Quantity: request.Quantity,
            Notes: request.Notes,
            AvailableStores: availableStores,
            AvailableProducts: availableProducts,
            PromptQuestionOrSummary: $"Created Stock Requisition **`{created.RequisitionNumber}`** requesting **{request.Quantity} unit(s)** of **{resolvedVariant.Product.Name}** for **{resolvedStore.Name}** (Status: Pending).");
    }

    public async Task<AiCreateInventoryOrderResultDto> InteractiveCreateInventoryOrderAsync(
        AiCreateInventoryOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("create movement / inventory orders");

        var stores = await SafeToListAsync(_storeRepository.GetQueryable().Where(s => s.IsActive).OrderBy(s => s.Name), cancellationToken);
        var variants = await SafeToListAsync(
            _variantRepository.GetQueryable().Include(v => v.Product).Where(v => v.IsActive).OrderBy(v => v.Product.Name).Take(50),
            cancellationToken);

        var availableStores = stores.Select(s => s.Name).ToList();
        var availableProducts = variants.Select(v => $"{v.Product.Name} ({v.Sku})").ToList();

        var isStoreToStore = (request.TransferType ?? "HqToStore").Contains("StoreToStore", StringComparison.OrdinalIgnoreCase);
        var orderType = isStoreToStore ? InventoryOrderType.StoreToStore : InventoryOrderType.HqToStore;

        var destStore = ResolveStore(stores, request.DestinationStoreId, request.DestinationStoreName);
        var srcStore = isStoreToStore ? ResolveStore(stores, null, request.SourceStoreName, fallbackSingle: false) : null;
        var resolvedVariant = ResolveVariant(variants, request.ProductNameOrSku);

        var missing = new List<string>();
        if (isStoreToStore && srcStore == null) missing.Add("Source Store");
        if (destStore == null) missing.Add("Destination Store");
        if (resolvedVariant == null) missing.Add("Product / SKU");
        if (!request.Quantity.HasValue || request.Quantity.Value <= 0) missing.Add("Quantity (units)");

        if (missing.Count > 0)
        {
            var foundParts = new List<string>();
            if (destStore != null) foundParts.Add($"Destination Store: **{destStore.Name}** (`{destStore.Code}`)");
            if (resolvedVariant != null) foundParts.Add($"Product: **{resolvedVariant.Product.Name}** (`{resolvedVariant.Sku}`)");

            var foundIntro = foundParts.Count > 0 ? $"I found {string.Join(" and ", foundParts)}. " : string.Empty;
            return new AiCreateInventoryOrderResultDto(
                IsComplete: false,
                WasCreated: false,
                MissingFields: missing,
                OrderId: null,
                OrderNumber: null,
                TransferType: orderType.ToString(),
                SourceStoreId: srcStore?.Id,
                SourceStoreName: srcStore?.Name,
                DestinationStoreId: destStore?.Id,
                DestinationStoreName: destStore?.Name,
                VariantId: resolvedVariant?.Id,
                ProductName: resolvedVariant?.Product.Name ?? request.ProductNameOrSku,
                ProductSku: resolvedVariant?.Sku,
                Quantity: request.Quantity,
                DriverName: request.DriverName,
                DriverPhone: request.DriverPhone,
                VehiclePlateNumber: request.VehiclePlateNumber,
                Notes: request.Notes,
                AvailableStores: availableStores,
                AvailableProducts: availableProducts,
                PromptQuestionOrSummary: $"{foundIntro}To create this Movement Order ({orderType}), please enter **{string.Join(", ", missing)}** (and optional Driver / Notes) in the pre-filled form below or reply directly in chat.");
        }

        if (!request.CommitNow)
        {
            var route = isStoreToStore ? $"**{srcStore!.Name}** → **{destStore!.Name}**" : $"**HQ Central Warehouse** → **{destStore!.Name}**";
            return new AiCreateInventoryOrderResultDto(
                IsComplete: true,
                WasCreated: false,
                MissingFields: [],
                OrderId: null,
                OrderNumber: null,
                TransferType: orderType.ToString(),
                SourceStoreId: srcStore?.Id,
                SourceStoreName: srcStore?.Name ?? "HQ Central Warehouse",
                DestinationStoreId: destStore.Id,
                DestinationStoreName: destStore.Name,
                VariantId: resolvedVariant!.Id,
                ProductName: resolvedVariant.Product.Name,
                ProductSku: resolvedVariant.Sku,
                Quantity: request.Quantity,
                DriverName: request.DriverName,
                DriverPhone: request.DriverPhone,
                VehiclePlateNumber: request.VehiclePlateNumber,
                Notes: request.Notes,
                AvailableStores: availableStores,
                AvailableProducts: availableProducts,
                PromptQuestionOrSummary: $"Movement Order ready: **{request.Quantity} unit(s)** of **{resolvedVariant.Product.Name}** (`{resolvedVariant.Sku}`) via {route}. Click **Confirm & Create Movement Order** below.");
        }

        var created = await _mediator.Send(new CreateInventoryOrderCommand(new CreateInventoryOrderDto
        {
            Type = orderType,
            SourceStoreId = isStoreToStore ? srcStore?.Id : null,
            DestinationStoreId = destStore!.Id,
            DriverName = request.DriverName?.Trim(),
            DriverPhone = request.DriverPhone?.Trim(),
            VehiclePlateNumber = request.VehiclePlateNumber?.Trim(),
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? "Created via RetailOS AI Agent" : request.Notes.Trim(),
            Items =
            [
                new CreateInventoryOrderItemDto
                {
                    VariantId = resolvedVariant!.Id,
                    QuantityOrdered = request.Quantity!.Value
                }
            ]
        }), cancellationToken);

        return new AiCreateInventoryOrderResultDto(
            IsComplete: true,
            WasCreated: true,
            MissingFields: [],
            OrderId: created.Id,
            OrderNumber: created.OrderNumber,
            TransferType: orderType.ToString(),
            SourceStoreId: srcStore?.Id,
            SourceStoreName: srcStore?.Name ?? "HQ Central Warehouse",
            DestinationStoreId: destStore.Id,
            DestinationStoreName: destStore.Name,
            VariantId: resolvedVariant.Id,
            ProductName: resolvedVariant.Product.Name,
            ProductSku: resolvedVariant.Sku,
            Quantity: request.Quantity,
            DriverName: request.DriverName,
            DriverPhone: request.DriverPhone,
            VehiclePlateNumber: request.VehiclePlateNumber,
            Notes: request.Notes,
            AvailableStores: availableStores,
            AvailableProducts: availableProducts,
            PromptQuestionOrSummary: $"Created Movement Order **`{created.OrderNumber}`** for **{request.Quantity} unit(s)** of **{resolvedVariant.Product.Name}** (`{resolvedVariant.Sku}`) to **{destStore.Name}** (Status: Draft).");
    }

    public async Task<AiRequisitionActionResultDto> ActOnStockRequisitionAsync(
        AiRequisitionActionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("update stock requisitions");
        var q = (request.RequisitionNumberOrId ?? string.Empty).Trim().ToLowerInvariant();
        var list = await SafeToListAsync(_requisitionRepository.GetQueryable().Include(r => r.Items), cancellationToken);
        var match = list.FirstOrDefault(r => r.RequisitionNumber.ToLowerInvariant().Equals(q) || r.Id.ToString().ToLowerInvariant() == q);

        if (match == null)
            return new AiRequisitionActionResultDto(null, request.RequisitionNumberOrId, request.Action, false, $"No stock requisition matched '{request.RequisitionNumberOrId}'.");

        var action = NormalizeRequisitionAction(request.Action);
        if (!request.CommitNow)
            return new AiRequisitionActionResultDto(match.Id, match.RequisitionNumber, action, false, $"Ready to **{action}** stock requisition **`{match.RequisitionNumber}`**. Click Confirm below.");

        switch (action)
        {
            case "Review":
                await _mediator.Send(new ReviewStockRequisitionCommand(match.Id), cancellationToken);
                break;
            case "Approve":
                await _mediator.Send(new ApproveStockRequisitionCommand(match.Id, new ApproveRequisitionDto
                {
                    FulfillmentPlans =
                    [
                        new FulfillmentPlanDto
                        {
                            SourceStoreId = null,
                            Items = match.Items.Select(i => new FulfillmentPlanItemDto
                            {
                                VariantId = i.VariantId,
                                Quantity = i.QuantityRequested
                            }).ToList()
                        }
                    ]
                }), cancellationToken);
                break;
            case "Reject":
                await _mediator.Send(new RejectStockRequisitionCommand(match.Id, request.Reason ?? "Rejected via RetailOS AI Agent"), cancellationToken);
                break;
            case "Cancel":
                await _mediator.Send(new CancelStockRequisitionCommand(match.Id), cancellationToken);
                break;
        }

        return new AiRequisitionActionResultDto(match.Id, match.RequisitionNumber, action, true, $"Successfully executed **{action}** on stock requisition **`{match.RequisitionNumber}`**.");
    }

    public async Task<AiInventoryOrderListDto> ListInventoryOrdersAsync(CancellationToken cancellationToken = default)
    {
        var list = await SafeToListAsync(
            _orderRepository.GetQueryable()
                .Include(o => o.DestinationStore)
                .Include(o => o.Items)
                .OrderByDescending(o => o.CreatedAt)
                .Take(30),
            cancellationToken);

        var items = list.Select(o => new AiInventoryOrderSummaryDto(
            o.Id, o.OrderNumber, o.Type.ToString(), o.Status.ToString(), o.DestinationStore?.Name ?? "Store", o.Items.Count, o.CreatedAt)).ToList();

        var summary = items.Count == 0
            ? "No inventory transfer/restock orders found."
            : $"Found {items.Count} inventory order(s): {string.Join("; ", items.Take(6).Select(o => $"{o.OrderNumber} ({o.DestinationStore}, {o.Status})"))}.";

        return new AiInventoryOrderListDto(items.Count, items, summary);
    }

    public async Task<AiInventoryOrderActionResultDto> ActOnInventoryOrderAsync(
        AiInventoryOrderActionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("update inventory orders");
        var q = (request.OrderNumberOrId ?? string.Empty).Trim().ToLowerInvariant();
        var list = await SafeToListAsync(_orderRepository.GetQueryable().Include(o => o.Items), cancellationToken);
        var match = list.FirstOrDefault(o => o.OrderNumber.ToLowerInvariant().Equals(q) || o.Id.ToString().ToLowerInvariant() == q);

        if (match == null)
            return new AiInventoryOrderActionResultDto(null, request.OrderNumberOrId, request.Action, false, $"No inventory order matched '{request.OrderNumberOrId}'.");

        var action = NormalizeOrderAction(request.Action);
        if (!request.CommitNow)
            return new AiInventoryOrderActionResultDto(match.Id, match.OrderNumber, action, false, $"Ready to **{action}** inventory order **`{match.OrderNumber}`**. Click Confirm below.");

        switch (action)
        {
            case "Dispatch":
                await _mediator.Send(new DispatchInventoryOrderCommand(match.Id, null), cancellationToken);
                break;
            case "Receive":
                await _mediator.Send(new ReceiveInventoryOrderCommand(match.Id, new ReceiveInventoryOrderDto
                {
                    Items = match.Items.Select(i => new ReceiveItemDto
                    {
                        ItemId = i.Id,
                        QuantityReceived = i.QuantityOrdered
                    }).ToList()
                }), cancellationToken);
                break;
            case "Approve":
                await _mediator.Send(new ApproveInventoryOrderCommand(match.Id), cancellationToken);
                break;
            case "Cancel":
                await _mediator.Send(new CancelInventoryOrderCommand(match.Id), cancellationToken);
                break;
        }

        return new AiInventoryOrderActionResultDto(match.Id, match.OrderNumber, action, true, $"Successfully executed **{action}** on inventory order **`{match.OrderNumber}`**.");
    }

    // ═════════════════════════════════════════════════════════════════════
    // 5. GIFT CARD EXTRAS (LINK/UNLINK CUSTOMER & BALANCE TRANSFER)
    // ═════════════════════════════════════════════════════════════════════

    public async Task<AiGiftCardLinkResultDto> LinkOrUnlinkGiftCardCustomerAsync(
        AiGiftCardLinkRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("link or unlink gift cards");
        var cardNo = (request.CardNumber ?? string.Empty).Trim().TrimStart('#');
        var cards = await SafeToListAsync(_giftCardRepository.GetQueryable(), cancellationToken);
        var card = cards.FirstOrDefault(c => c.CardNumber.Equals(cardNo, StringComparison.OrdinalIgnoreCase) || c.CardNumber.Contains(cardNo, StringComparison.OrdinalIgnoreCase));

        if (card == null)
            return new AiGiftCardLinkResultDto(null, cardNo, null, null, request.Unlink, false, $"Could not find gift card '{cardNo}'.");

        if (request.Unlink)
        {
            if (!request.CommitNow)
                return new AiGiftCardLinkResultDto(card.Id, card.CardNumber, null, null, true, false, $"Ready to unlink customer from gift card **`{card.CardNumber}`**. Click Confirm below.");

            await _mediator.Send(new UnlinkGiftCardCustomerCommand(card.Id), cancellationToken);
            return new AiGiftCardLinkResultDto(card.Id, card.CardNumber, null, null, true, true, $"Unlinked customer from gift card **`{card.CardNumber}`**.");
        }

        var cq = (request.CustomerQuery ?? string.Empty).Trim().ToLowerInvariant();
        var customers = await SafeToListAsync(_customerRepository.GetQueryable(), cancellationToken);
        var customer = customers.FirstOrDefault(c =>
            ($"{c.FirstName} {c.LastName}".Trim().ToLowerInvariant().Contains(cq)) ||
            (c.Email != null && c.Email.ToLowerInvariant().Contains(cq)) ||
            (c.Phone != null && c.Phone.ToLowerInvariant().Contains(cq)));

        if (customer == null)
            return new AiGiftCardLinkResultDto(card.Id, card.CardNumber, null, request.CustomerQuery, false, false, $"Could not find a customer matching '{request.CustomerQuery}'.");

        var custName = $"{customer.FirstName} {customer.LastName}".Trim();
        if (!request.CommitNow)
            return new AiGiftCardLinkResultDto(card.Id, card.CardNumber, customer.Id, custName, false, false, $"Ready to link gift card **`{card.CardNumber}`** to customer **{custName}**. Click Confirm Link below.");

        await _mediator.Send(new LinkGiftCardCustomerCommand(card.Id, customer.Id), cancellationToken);
        return new AiGiftCardLinkResultDto(card.Id, card.CardNumber, customer.Id, custName, false, true, $"Linked gift card **`{card.CardNumber}`** to customer **{custName}**.");
    }

    public async Task<AiGiftCardTransferResultDto> TransferGiftCardBalanceAsync(
        AiGiftCardTransferRequestDto request,
        CancellationToken cancellationToken = default)
    {
        EnsureTenantWriteAllowed("transfer gift card balances");
        var src = (request.SourceCardNumber ?? string.Empty).Trim().TrimStart('#').ToUpperInvariant();
        var dst = (request.DestinationCardNumber ?? string.Empty).Trim().TrimStart('#').ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst) || request.Amount <= 0m)
            return new AiGiftCardTransferResultDto(src, dst, request.Amount, false, "Please provide source card number, destination card number, and a positive amount.");

        if (!request.CommitNow)
            return new AiGiftCardTransferResultDto(src, dst, request.Amount, false, $"Ready to transfer **₦{request.Amount:N2}** from **`{src}`** → **`{dst}`**. Click Confirm Transfer below.");

        await _mediator.Send(new TransferCardBalanceCommand(new TransferCardBalanceDto
        {
            SourceCardNumber = src,
            DestinationCardNumber = dst,
            Amount = request.Amount,
            Notes = request.Notes ?? "Transfer confirmed via RetailOS AI Agent"
        }), cancellationToken);

        return new AiGiftCardTransferResultDto(src, dst, request.Amount, true, $"Transferred **₦{request.Amount:N2}** from **`{src}`** to **`{dst}`** successfully.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private void EnsureTenantWriteAllowed(string actionName)
    {
        if (_tenantContext.IsSuperAdmin)
            throw new UnauthorizedAccessException($"System Super Admins have read-only oversight over tenant operational records and cannot {actionName}.");
    }

    private static PromotionType ParsePromotionType(string? s)
        => Enum.TryParse<PromotionType>(s?.Trim(), true, out var t) ? t : PromotionType.Percent;

    private static PromotionScope ParsePromotionScope(string? s)
        => Enum.TryParse<PromotionScope>(s?.Trim(), true, out var sc) ? sc : PromotionScope.Cart;

    private static string NormalizeRequisitionAction(string? a)
    {
        var s = (a ?? "Approve").Trim().ToLowerInvariant();
        if (s.Contains("reject")) return "Reject";
        if (s.Contains("cancel")) return "Cancel";
        if (s.Contains("review")) return "Review";
        return "Approve";
    }

    private static string NormalizeOrderAction(string? a)
    {
        var s = (a ?? "Dispatch").Trim().ToLowerInvariant();
        if (s.Contains("receive") || s.Contains("deliver")) return "Receive";
        if (s.Contains("cancel")) return "Cancel";
        if (s.Contains("approve")) return "Approve";
        return "Dispatch";
    }

    private POS.Domain.Entities.Store? ResolveStore(
        List<POS.Domain.Entities.Store> stores,
        Guid? storeId,
        string? storeName,
        bool fallbackSingle = true)
    {
        if (storeId.HasValue)
        {
            var byId = stores.FirstOrDefault(s => s.Id == storeId.Value);
            if (byId != null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(storeName))
        {
            var q = storeName.Trim().ToLowerInvariant();
            var byName = stores.FirstOrDefault(s => s.Name.ToLowerInvariant().Contains(q) || s.Code.ToLowerInvariant().Equals(q));
            if (byName != null) return byName;
        }
        if (fallbackSingle && stores.Count == 1) return stores[0];
        if (fallbackSingle && _tenantContext.StoreId.HasValue)
            return stores.FirstOrDefault(s => s.Id == _tenantContext.StoreId.Value);
        return null;
    }

    private static POS.Domain.Entities.ProductVariant? ResolveVariant(
        List<POS.Domain.Entities.ProductVariant> variants,
        string? productNameOrSku)
    {
        if (string.IsNullOrWhiteSpace(productNameOrSku)) return null;
        var q = productNameOrSku.Trim().ToLowerInvariant();
        // Also strip trailing "(SKU-...)" if selected from dropdown display label
        var baseName = q.Contains('(') ? q[..q.IndexOf('(')].Trim() : q;
        return variants.FirstOrDefault(v =>
            v.Sku.ToLowerInvariant().Equals(q) ||
            q.Contains(v.Sku.ToLowerInvariant()) ||
            v.Product.MasterSku.ToLowerInvariant().Equals(q) ||
            v.Product.Name.ToLowerInvariant().Contains(baseName));
    }

    private static async Task<List<T>> SafeToListAsync<T>(IQueryable<T> query, CancellationToken cancellationToken)
        => query is IAsyncEnumerable<T> ? await query.ToListAsync(cancellationToken) : query.ToList();
}
