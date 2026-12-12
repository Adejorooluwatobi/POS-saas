using System;
using System.Collections.Generic;

namespace POS.AI.Models;

// ═══════════════════════════════════════════════════════════════════════════
// WAVE 1: CUSTOMERS, STAFF, ROLES, STORES, TENANTS & SUBSCRIPTIONS
// ═══════════════════════════════════════════════════════════════════════════

public record AiCustomerItemDto(
    Guid Id,
    string FullName,
    string? Email,
    string? Phone,
    string? LoyaltyCardNo,
    string Tier,
    int PointsBalance,
    bool IsActive
);

public record AiCustomerListReportDto(
    int TotalCustomers,
    int ActiveCustomers,
    List<AiCustomerItemDto> Customers,
    string Summary
);

public record AiCreateCustomerRequestDto(
    string? FirstName = null,
    string? LastName = null,
    string? Phone = null,
    string? Email = null,
    Guid? StoreId = null,
    bool CommitNow = false
);

public record AiCreateCustomerResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? CustomerId,
    string? FirstName,
    string? LastName,
    string? Phone,
    string? Email,
    string? LoyaltyCardNo,
    string PromptQuestionOrSummary
);

public record AiCustomerTransactionsReportDto(
    Guid CustomerId,
    string CustomerName,
    int TotalTransactions,
    decimal TotalSpent,
    List<AiTransactionSummaryItemDto> Transactions,
    string Summary
);

public record AiStaffItemDto(
    Guid Id,
    string EmployeeNo,
    string FullName,
    string Email,
    string SystemRole,
    string? CustomRoleName,
    string? StoreName,
    bool IsActive,
    bool IsDeleted
);

public record AiStaffListReportDto(
    int TotalStaff,
    int ActiveStaff,
    List<AiStaffItemDto> Staff,
    string Summary
);

public record AiCreateStaffRequestDto(
    string? FirstName = null,
    string? LastName = null,
    string? Email = null,
    string? RoleName = null,
    Guid? StoreId = null,
    string? StoreName = null,
    string? EmployeeNo = null,
    bool CommitNow = false
);

public record AiCreateStaffResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? StaffId,
    string? FirstName,
    string? LastName,
    string? Email,
    string ResolvedSystemRole,
    Guid? ResolvedRoleId,
    string? ResolvedRoleName,
    Guid? ResolvedStoreId,
    string? ResolvedStoreName,
    string? EmployeeNo,
    string? GeneratedPassword,
    string? GeneratedPin,
    List<string> AvailableStores,
    List<string> AvailableRoles,
    string PromptQuestionOrSummary
);

public record AiStaffLifecycleRequestDto(
    string StaffQuery,
    string Action = "SoftDelete", // "SoftDelete" | "Restore" | "ResetPassword"
    bool CommitNow = false
);

public record AiStaffLifecycleResultDto(
    Guid? StaffId,
    string StaffName,
    string? Email,
    string Action,
    bool Executed,
    string? GeneratedPassword,
    string? GeneratedPin,
    string Summary
);

public record AiRoleItemDto(
    Guid Id,
    string Name,
    string SystemRole,
    string? Description,
    bool IsActive
);

public record AiRoleListReportDto(
    int TotalRoles,
    List<AiRoleItemDto> Roles,
    string Summary
);

public record AiCreateRoleRequestDto(
    string? Name = null,
    string? SystemRole = null,
    string? Description = null,
    bool CommitNow = false
);

public record AiCreateRoleResultDto(
    bool IsComplete,
    bool WasCreated,
    Guid? RoleId,
    string? Name,
    string ResolvedSystemRole,
    string? Description,
    string Summary
);

public record AiCreateStoreRequestDto(
    string? Name = null,
    string? Code = null,
    string? City = null,
    string? Address = null,
    string? Phone = null,
    bool CommitNow = false
);

public record AiCreateStoreResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? StoreId,
    string? Name,
    string? Code,
    string? City,
    string? Address,
    string? Phone,
    string PromptQuestionOrSummary
);

public record AiSoftDeactivateRequestDto(
    string EntityType, // "Customer" | "Store" | "Product" | "Category" | "Promotion" | "Coupon"
    string TargetQuery,
    bool CommitNow = false
);

public record AiSoftDeactivateResultDto(
    string EntityType,
    Guid? EntityId,
    string EntityLabel,
    bool Executed,
    string Summary
);

// SuperAdmin Tenant & Subscription Management
public record AiCreateTenantRequestDto(
    string? BusinessName = null,
    string? Slug = null,
    string? ContactEmail = null,
    string? ContactPhone = null,
    string? AdminFirstName = null,
    string? AdminLastName = null,
    string? AdminEmail = null,
    string? Plan = "Starter",
    string? DurationType = "30_DAYS",
    int MaxStores = 1,
    int MaxStaff = 5,
    int MaxTerminals = 2,
    bool IsTrial = true,
    bool CommitNow = false
);

public record AiCreateTenantResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? TenantId,
    string? BusinessName,
    string? Slug,
    string? ContactEmail,
    string? AdminFirstName,
    string? AdminLastName,
    string? AdminEmail,
    string Plan,
    string? GeneratedAdminPassword,
    string PromptQuestionOrSummary
);

public record AiTenantLifecycleRequestDto(
    string TenantQuery,
    string Action, // "Suspend" | "Activate" | "SoftDelete" | "Restore"
    bool CommitNow = false
);

public record AiTenantLifecycleResultDto(
    Guid? TenantId,
    string BusinessName,
    string Action,
    bool Executed,
    string Summary
);

public record AiManageSubscriptionRequestDto(
    string TenantQuery,
    string? Plan = null,
    string? Status = null,
    int? MaxStores = null,
    int? MaxStaff = null,
    int? MaxTerminals = null,
    decimal? MonthlyPrice = null,
    int? ExtendDays = null,
    bool CommitNow = false
);

public record AiManageSubscriptionResultDto(
    Guid? TenantId,
    string TenantName,
    string CurrentPlan,
    string CurrentStatus,
    int MaxStores,
    int MaxStaff,
    int MaxTerminals,
    decimal MonthlyPrice,
    DateTimeOffset CurrentPeriodEnd,
    bool Executed,
    bool HasProposedChanges,
    string Summary
);

// ═══════════════════════════════════════════════════════════════════════════
// WAVE 2: CATALOG LISTING, PROMOTIONS, COUPONS, LOYALTY, SUPPLY CHAIN & GIFT CARD EXTRAS
// ═══════════════════════════════════════════════════════════════════════════

public record AiProductListItemDto(
    Guid Id,
    string Name,
    string MasterSku,
    string CategoryName,
    decimal BasePrice,
    bool IsActive
);

public record AiProductListReportDto(
    int TotalProducts,
    int ActiveProducts,
    List<AiProductListItemDto> Products,
    string Summary
);

public record AiCategoryListItemDto(
    Guid Id,
    string Name,
    string Slug,
    bool IsActive
);

public record AiCategoryListReportDto(
    int TotalCategories,
    List<AiCategoryListItemDto> Categories,
    string Summary
);

public record AiPromotionItemDto(
    Guid Id,
    string Name,
    string Type,
    string Scope,
    decimal Value,
    string? Code,
    bool IsActive,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    int CouponCount
);

public record AiPromotionListReportDto(
    int TotalPromotions,
    int ActivePromotions,
    List<AiPromotionItemDto> Promotions,
    string Summary
);

public record AiCreatePromotionRequestDto(
    string? Name = null,
    string? Type = "Percent",
    string? Scope = "Cart",
    decimal? Value = null,
    string? Code = null,
    decimal? MinPurchase = null,
    int? DurationDays = 30,
    Guid? StoreId = null,
    bool CommitNow = false
);

public record AiCreatePromotionResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? PromotionId,
    string? Name,
    string Type,
    string Scope,
    decimal? Value,
    string? Code,
    string PromptQuestionOrSummary
);

public record AiCreateCouponRequestDto(
    string? PromotionNameOrCode = null,
    string? CouponCode = null,
    int MaxUses = 50,
    bool SingleUsePerCustomer = true,
    int? ExpiryDays = 30,
    bool CommitNow = false
);

public record AiCreateCouponResultDto(
    bool IsComplete,
    bool WasCreated,
    Guid? CouponId,
    string? PromotionName,
    string? CouponCode,
    int MaxUses,
    string Summary,
    List<string>? AvailablePromotions = null
);

public record AiLoyaltyOverviewDto(
    bool LoyaltyProgramEnabled,
    decimal EarnRate,
    decimal RedeemRate,
    int MinRedemptionPoints,
    int RecentLedgerCount,
    List<AiLoyaltyLedgerItemDto> RecentEntries,
    string Summary
);

public record AiLoyaltyLedgerItemDto(
    Guid Id,
    string CustomerName,
    int Delta,
    int BalanceAfter,
    string Reason,
    DateTimeOffset CreatedAt
);

public record AiUpdateLoyaltySettingsRequestDto(
    bool? Enabled = null,
    decimal? EarnRate = null,
    decimal? RedeemRate = null,
    int? MinRedemptionPoints = null,
    bool CommitNow = false
);

public record AiUpdateLoyaltySettingsResultDto(
    bool LoyaltyProgramEnabled,
    decimal EarnRate,
    decimal RedeemRate,
    int MinRedemptionPoints,
    bool Executed,
    string Summary
);

public record AiStockRequisitionItemSummaryDto(
    Guid Id,
    string RequisitionNumber,
    string StoreName,
    string Status,
    int ItemCount,
    DateTimeOffset CreatedAt
);

public record AiStockRequisitionListDto(
    int TotalCount,
    List<AiStockRequisitionItemSummaryDto> Requisitions,
    string Summary
);

public record AiRequisitionActionRequestDto(
    string RequisitionNumberOrId,
    string Action, // "Review" | "Approve" | "Reject" | "Cancel"
    string? Reason = null,
    bool CommitNow = false
);

public record AiRequisitionActionResultDto(
    Guid? RequisitionId,
    string RequisitionNumber,
    string Action,
    bool Executed,
    string Summary
);

public record AiInventoryOrderSummaryDto(
    Guid Id,
    string OrderNumber,
    string Type,
    string Status,
    string DestinationStore,
    int ItemCount,
    DateTimeOffset CreatedAt
);

public record AiInventoryOrderListDto(
    int TotalCount,
    List<AiInventoryOrderSummaryDto> Orders,
    string Summary
);

public record AiInventoryOrderActionRequestDto(
    string OrderNumberOrId,
    string Action, // "Dispatch" | "Approve" | "Cancel"
    string? Notes = null,
    bool CommitNow = false
);

public record AiInventoryOrderActionResultDto(
    Guid? OrderId,
    string OrderNumber,
    string Action,
    bool Executed,
    string Summary
);

public record AiCreateInventoryOrderRequestDto(
    string? TransferType = "HqToStore", // "HqToStore" | "StoreToStore"
    string? SourceStoreName = null,
    string? DestinationStoreName = null,
    Guid? DestinationStoreId = null,
    string? ProductNameOrSku = null,
    int? Quantity = null,
    string? DriverName = null,
    string? DriverPhone = null,
    string? VehiclePlateNumber = null,
    string? Notes = null,
    bool CommitNow = false
);

public record AiCreateInventoryOrderResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? OrderId,
    string? OrderNumber,
    string TransferType,
    Guid? SourceStoreId,
    string? SourceStoreName,
    Guid? DestinationStoreId,
    string? DestinationStoreName,
    Guid? VariantId,
    string? ProductName,
    string? ProductSku,
    int? Quantity,
    string? DriverName,
    string? DriverPhone,
    string? VehiclePlateNumber,
    string? Notes,
    List<string> AvailableStores,
    List<string> AvailableProducts,
    string PromptQuestionOrSummary
);

public record AiCreateStockRequisitionRequestDto(
    string? RequestingStoreName = null,
    Guid? RequestingStoreId = null,
    string? ProductNameOrSku = null,
    int? Quantity = null,
    string? Notes = null,
    bool CommitNow = false
);

public record AiCreateStockRequisitionResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? RequisitionId,
    string? RequisitionNumber,
    Guid? RequestingStoreId,
    string? RequestingStoreName,
    Guid? VariantId,
    string? ProductName,
    string? ProductSku,
    int? Quantity,
    string? Notes,
    List<string> AvailableStores,
    List<string> AvailableProducts,
    string PromptQuestionOrSummary
);

public record AiGiftCardLinkRequestDto(
    string CardNumber,
    string? CustomerQuery = null,
    bool Unlink = false,
    bool CommitNow = false
);

public record AiGiftCardLinkResultDto(
    Guid? CardId,
    string CardNumber,
    Guid? CustomerId,
    string? CustomerName,
    bool Unlink,
    bool Executed,
    string Summary
);

public record AiGiftCardTransferRequestDto(
    string SourceCardNumber,
    string DestinationCardNumber,
    decimal Amount,
    string? Notes = null,
    bool CommitNow = false
);

public record AiGiftCardTransferResultDto(
    string SourceCardNumber,
    string DestinationCardNumber,
    decimal Amount,
    bool Executed,
    string Summary
);

// ═══════════════════════════════════════════════════════════════════════════
// WAVE 3: TERMINALS, READ-ONLY TRANSACTIONS/TILLS, ANALYTICS & AUDIT LOGS
// ═══════════════════════════════════════════════════════════════════════════

public record AiTerminalItemDto(
    Guid Id,
    string TerminalCode,
    string Label,
    string StoreName,
    string Status,
    string? PairingCode,
    DateTimeOffset? LastPingAt
);

public record AiTerminalListReportDto(
    int TotalTerminals,
    int OnlineTerminals,
    List<AiTerminalItemDto> Terminals,
    string Summary
);

public record AiCreateTerminalRequestDto(
    string? Label = null,
    string? StoreName = null,
    Guid? StoreId = null,
    string? IpAddress = null,
    bool CommitNow = false
);

public record AiCreateTerminalResultDto(
    bool IsComplete,
    bool WasCreated,
    Guid? TerminalId,
    string? TerminalCode,
    string? Label,
    string? StoreName,
    string? PairingCode,
    string Summary,
    List<string>? AvailableStores = null
);

public record AiTerminalActionRequestDto(
    string TerminalQuery,
    string Action, // "Disconnect" | "ReconnectPin"
    bool CommitNow = false
);

public record AiTerminalActionResultDto(
    Guid? TerminalId,
    string TerminalLabel,
    string Action,
    string? ReconnectPin,
    bool Executed,
    string Summary
);

public record AiTransactionSummaryItemDto(
    Guid Id,
    string ReceiptNumber,
    string StoreName,
    string CashierName,
    string? CustomerName,
    string Status,
    decimal GrandTotal,
    DateTimeOffset CreatedAt
);

public record AiTransactionReadOnlyReportDto(
    int TotalMatched,
    decimal TotalVolume,
    List<AiTransactionSummaryItemDto> Transactions,
    string Summary
);

public record AiTillSessionItemDto(
    Guid Id,
    string TerminalLabel,
    string StaffName,
    string Status,
    decimal OpeningFloat,
    decimal? ClosingCash,
    decimal? Variance,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt
);

public record AiTillSessionReadOnlyReportDto(
    int TotalSessions,
    int OpenSessions,
    List<AiTillSessionItemDto> Sessions,
    string Summary
);

public record AiExecutiveAnalyticsReportDto(
    string ReportType,
    int LookbackDays,
    List<string> Highlights,
    object? TopProducts,
    object? BusiestHours,
    object? ProfitMargin,
    string Summary
);

public record AiAuditLogItemDto(
    Guid Id,
    string Action,
    string EntityType,
    string EntityId,
    string ActorName,
    string? RequestPath,
    DateTimeOffset CreatedAt
);

public record AiAuditLogReadOnlyReportDto(
    int TotalEntries,
    List<AiAuditLogItemDto> Entries,
    string Summary
);
