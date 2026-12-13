using System;
using System.Collections.Generic;

namespace POS.AI.Models;

// ── 1. Deep Product 360° Profile ──────────────────────────────────────────

public record AiProductStoreBreakdownDto(
    Guid StoreId,
    string StoreName,
    string? StoreCity,
    int QuantityOnHand,
    int QuantityReserved,
    int QuantityAvailable,
    int ReorderPoint,
    string StockStatus,
    decimal SellingPrice,
    decimal? CostPrice,
    decimal? RollPrice,
    decimal? PackPrice,
    bool HasStorePriceOverride,
    string PriceSource,
    decimal MarginPercent,
    decimal RetailValuation
);

public record AiProductBatchInfoDto(
    string BatchNumber,
    string StoreName,
    int QuantityOnHand,
    int QuantityAvailable,
    DateTimeOffset? ProductionDate,
    DateTimeOffset? ExpiryDate,
    int? DaysUntilExpiry,
    string ExpiryStatus
);

public record AiProductDeliveryOriginDto(
    string OrderNumber,
    string TransferType,
    string DeliveredFrom,
    string DeliveredTo,
    string Status,
    int QuantityOrdered,
    int? QuantityReceived,
    string? BatchNumber,
    DateTimeOffset? ExpiryDate,
    string? DriverName,
    string? DriverPhone,
    string? VehiclePlateNumber,
    string? ReceivedByStaff,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? ReceivedAt,
    DateTimeOffset CreatedAt
);

public record AiProductStockMovementDto(
    string StoreName,
    int QuantityChange,
    int BalanceAfter,
    string? Reason,
    string? ReferenceType,
    DateTimeOffset CreatedAt
);

public record AiProductDeepProfileDto(
    bool Found,
    Guid? ProductId,
    string Name,
    string MasterSku,
    string CategoryName,
    string? Brand,
    string? Description,
    bool IsActive,
    decimal BasePrice,
    decimal? CostPrice,
    decimal? RollPrice,
    decimal? PackPrice,
    decimal TaxRate,
    int TotalQuantityOnHand,
    int TotalQuantityAvailable,
    decimal TotalRetailValuation,
    decimal TotalCostValuation,
    List<string> Barcodes,
    List<AiProductStoreBreakdownDto> StoreBreakdowns,
    List<AiProductBatchInfoDto> Batches,
    List<AiProductDeliveryOriginDto> DeliveryHistory,
    List<AiProductStockMovementDto> RecentMovements,
    List<string> OtherMatchedProducts,
    string Summary
);

// ── 2. Deep Customer 360° Profile ─────────────────────────────────────────

public record AiCustomerGiftCardItemDto(
    string CardNumber,
    decimal Balance,
    decimal InitialValue,
    bool IsActive,
    string? IssuingStore,
    DateOnly? ExpiresAt
);

public record AiCustomerPurchaseDetailDto(
    string ReceiptNumber,
    string StoreName,
    string CashierName,
    string TerminalName,
    decimal GrandTotal,
    string Status,
    List<string> PaymentMethods,
    List<string> ItemsSummary,
    DateTimeOffset CreatedAt
);

public record AiCustomerDeepProfileDto(
    bool Found,
    Guid? CustomerId,
    string FullName,
    string? Phone,
    string? Email,
    string? LoyaltyCardNo,
    string Tier,
    int PointsBalance,
    bool IsActive,
    bool IsIdentityVerified,
    string RegistrationSource,
    string? RegisteredStoreName,
    decimal LifetimeSpend,
    int TotalTransactions,
    decimal AverageBasket,
    List<AiCustomerGiftCardItemDto> LinkedGiftCards,
    List<AiCustomerPurchaseDetailDto> RecentPurchases,
    List<string> MatchingCustomers,
    string Summary
);

// ── 3. Deep Categories & Catalog Summary ──────────────────────────────────

public record AiCategoryDeepItemDto(
    Guid CategoryId,
    string Name,
    int ProductCount,
    int ActiveVariantCount,
    int TotalStockUnits,
    decimal TotalRetailValuation,
    List<string> SampleProducts
);

public record AiCategoryDeepReportDto(
    int TotalCategories,
    int TotalProducts,
    int TotalStockUnits,
    List<AiCategoryDeepItemDto> Categories,
    string Summary
);

// ── 4. Staff & Terminal Performance Leaderboards ──────────────────────────

public record AiStaffLeaderboardItemDto(
    int Rank,
    Guid StaffId,
    string FullName,
    string EmployeeNo,
    string RoleName,
    string StoreName,
    int CompletedTransactions,
    int VoidedOrRefundedCount,
    decimal TotalUnitsSold,
    decimal TotalRevenue,
    decimal AverageBasket,
    string PerformanceBadge
);

public record AiStaffLeaderboardReportDto(
    int LookbackDays,
    string? StoreFilter,
    string TopSellerName,
    decimal TopSellerRevenue,
    decimal NetworkRevenue,
    int NetworkTransactions,
    List<AiStaffLeaderboardItemDto> Staff,
    string Summary
);

public record AiTerminalLeaderboardItemDto(
    int Rank,
    Guid TerminalId,
    string TerminalCode,
    string Label,
    string StoreName,
    string Status,
    string? ActiveCashier,
    int CompletedTransactions,
    decimal TotalRevenue,
    decimal AverageTicket,
    DateTimeOffset? LastPingAt,
    string PerformanceBadge
);

public record AiTerminalLeaderboardReportDto(
    int LookbackDays,
    string? StoreFilter,
    string TopTerminalLabel,
    decimal TopTerminalRevenue,
    int OnlineTerminalsCount,
    int TotalTerminalsCount,
    List<AiTerminalLeaderboardItemDto> Terminals,
    string Summary
);

// ── 5. Deep Till Sessions Audit ───────────────────────────────────────────

public record AiTillSessionDeepItemDto(
    Guid SessionId,
    string TerminalLabel,
    string StoreName,
    string CashierName,
    string Status,
    decimal OpeningFloat,
    decimal SalesTotal,
    int TransactionCount,
    decimal? ExpectedCash,
    decimal? ClosingCash,
    decimal? Variance,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    string? Notes
);

public record AiTillSessionDeepReportDto(
    int TotalSessions,
    int OpenSessions,
    int DiscrepancyCount,
    decimal TotalVariance,
    List<AiTillSessionDeepItemDto> Sessions,
    string Summary
);

// ── 6. Purchase & Gift Card Forensics (Registered vs Anonymous) ───────────

public record AiPurchaseForensicsItemDto(
    string RecordType,       // "SaleTransaction" | "GiftCardActivity"
    string ReferenceNumber,  // Receipt # or Card #
    string StoreName,
    string TerminalName,
    string StaffName,
    string BuyerType,        // "Registered Customer" | "Anonymous / Walk-in"
    string BuyerName,
    string? BuyerPhone,
    List<string> PaymentDetails, // e.g., "GiftCard #GC-123 (Registered: Musa)" or "GiftCard #GC-999 (Anonymous Card)"
    List<string> ItemsSummary,
    decimal Amount,
    string StatusOrAction,
    DateTimeOffset Timestamp
);

public record AiPurchaseForensicsReportDto(
    int TotalMatched,
    int RegisteredCustomerCount,
    int AnonymousBuyerCount,
    decimal TotalAmount,
    List<AiPurchaseForensicsItemDto> Records,
    string Summary
);

// ── 7. Deep Audit Logs ("Who Did This?") ──────────────────────────────────

public record AiAuditLogDeepItemDto(
    Guid Id,
    string Action,
    string EntityType,
    string EntityId,
    string ActorName,
    string? ActorEmail,
    string? StoreName,
    string? TerminalName,
    string? RequestPath,
    string? IpAddress,
    string ChangesSummary,
    DateTimeOffset CreatedAt
);

public record AiAuditLogDeepReportDto(
    int TotalEntries,
    List<AiAuditLogDeepItemDto> Entries,
    string Summary
);

// ── 8. Expiring Batches & Delivery Intelligence ───────────────────────────

public record AiExpiringBatchItemDto(
    string ProductName,
    string Sku,
    string StoreName,
    string BatchNumber,
    int QuantityAvailable,
    DateTimeOffset? ExpiryDate,
    int? DaysUntilExpiry,
    string Status
);

public record AiExpiringAndDeliveryReportDto(
    int ExpiredBatchCount,
    int ExpiringSoonCount,
    int TotalBatchesChecked,
    int RecentDeliveryCount,
    List<AiExpiringBatchItemDto> Batches,
    List<AiProductDeliveryOriginDto> RecentDeliveries,
    string Summary
);

// ── 9. Proactive Morning Briefing & Loss/Anomaly Alerts (Wave A #2) ───────

public record AiDailyBriefingAlertDto(
    string Category,        // "Expiry" | "Stockout" | "Delivery" | "CashVariance" | "VoidAnomaly"
    string Severity,        // "Critical" | "Warning" | "Info"
    string Title,
    string Detail,
    string SuggestedPrompt
);

public record AiDailyBriefingReportDto(
    DateTimeOffset GeneratedAt,
    string RoleScope,
    int TotalAlerts,
    int CriticalAlerts,
    int ExpiringWithin14DaysCount,
    int StockoutRiskCount,
    int PendingDeliveryCount,
    int CashVarianceCount,
    int ElevatedVoidStaffCount,
    List<AiDailyBriefingAlertDto> Alerts,
    string Summary
);

// ── 10. Vision Invoice / Waybill / Shelf-Tag Extraction Draft (Wave B #1) ─

public record AiInvoiceLineDraftDto(
    string ExtractedName,
    string? MatchedProductName,
    string? MatchedSku,
    Guid? MatchedVariantId,
    bool ExistsInCatalog,
    int Quantity,
    decimal? UnitCost,
    decimal? SuggestedSellingPrice,
    string? BatchNumber,
    string? ExpiryDate,
    string RecommendedAction // "AddStock" | "CreateProduct"
);

public record AiInvoiceScanDraftResultDto(
    string? SupplierName,
    string? DocumentReference,
    int TotalLinesExtracted,
    int MatchedCatalogCount,
    int NewProductCount,
    List<AiInvoiceLineDraftDto> Lines,
    string Summary
);
