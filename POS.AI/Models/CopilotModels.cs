using System;
using System.Collections.Generic;

namespace POS.AI.Models;

public record AiToolCapabilityDto(
    string ModuleKey,
    string ModuleName,
    string ToolName,
    string Description,
    string Category,
    bool SupportsDraftAndConfirm
);

public record CopilotHistoryMessageDto(
    string Role,
    string Content
);

public record CopilotChatRequestDto(
    string Prompt,
    Guid? StoreId = null,
    string? CurrentPage = null,
    List<CopilotHistoryMessageDto>? History = null,
    string? PreferredProvider = null, // "Auto" | "Gemini" | "Groq" | "Offline"
    Guid? SessionId = null,
    string? ImageBase64 = null,
    string? ImageMimeType = null,
    string? AttachmentBase64 = null,
    string? AttachmentFileName = null,
    string? AttachmentMimeType = null
);

public record AiAttachmentSummaryDto(
    Guid Id,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string StorageProvider,
    string DownloadUrl,
    string? PreviewUrl = null
);

public record CopilotActionCardDto(
    string CardType,
    string Title,
    string Subtitle,
    string StatusBadge,
    string Severity,
    string PrimaryActionLabel,
    string PrimaryActionEndpoint,
    object? Payload
);

public record CopilotChatResponseDto(
    string Prompt,
    string Reply,
    string ProviderUsed,
    List<string> ExecutedTools,
    List<CopilotActionCardDto> ActionCards,
    DateTimeOffset Timestamp,
    bool IsQuotaWarning = false,
    string? QuotaAlertBanner = null,
    bool AllCloudQuotasExhausted = false,
    Guid? SessionId = null,
    Guid? AssistantMessageId = null,
    AiAttachmentSummaryDto? UserAttachment = null
);

// Account-Synced PostgreSQL Chat History DTOs
public record AiChatSessionSummaryDto(
    Guid Id,
    string Title,
    Guid? StoreId,
    int MessageCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
);

public record AiChatMessageDto(
    Guid Id,
    string Role,
    string Text,
    string? Provider,
    List<string> Tools,
    List<object> ActionCards,
    DateTimeOffset CreatedAt,
    short? FeedbackRating = null,
    string? FeedbackNote = null,
    AiAttachmentSummaryDto? Attachment = null
);

public record AiChatSessionDetailDto(
    Guid Id,
    string Title,
    Guid? StoreId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    List<AiChatMessageDto> Messages
);

public record AppendAiChatMessageRequestDto(
    string Role,
    string Text,
    string? Provider = null,
    List<string>? Tools = null,
    List<object>? ActionCards = null
);

public record AiMessageFeedbackRequestDto(
    short Rating, // 1 = Thumbs Up, -1 = Thumbs Down, 0 = Clear
    string? Note = null
);

// ── 1. Gift Card Batch, Print & Security DTOs ─────────────────────────────

public record BatchIssueGiftCardsRequestDto(
    int Quantity,
    decimal InitialValue,
    Guid? IssuingStoreId = null,
    string? Prefix = null,
    bool ActivateNow = true,
    int? ExpiryMonths = 12,
    string? Notes = null,
    string PrintFormat = "Both" // "A4Grid" | "ThermalLabel" | "Both"
);

public record PrintableGiftCardItemDto(
    Guid Id,
    string CardNumber,
    string BarcodeValue,
    string QrPayload,
    decimal InitialValue,
    decimal Balance,
    string StoreName,
    string? ExpiresAt,
    bool IsActive
);

public record BatchIssueGiftCardsResultDto(
    string BatchReference,
    int QuantityRequested,
    int QuantityCreated,
    decimal InitialValuePerCard,
    decimal TotalBatchValue,
    string StoreName,
    string PrintFormat,
    DateTimeOffset IssuedAt,
    List<PrintableGiftCardItemDto> PrintableCards
);

public record EmptyGiftCardsScanResultDto(
    int TotalEmptyCardsCount,
    int InactiveOver30DaysCount,
    List<PrintableGiftCardItemDto> EmptyCards
);

public record GiftCardSecurityActionRequestDto(
    string CardNumberOrQuery,
    string ActionType = "Block", // "Block" | "Activate" | "ReplaceLost"
    string? Reason = null
);

public record GiftCardSecurityActionResultDto(
    Guid? CardId,
    string CardNumber,
    string CustomerName,
    decimal Balance,
    string ActionTaken,
    bool Executed,
    string? ReplacementCardNumber,
    string Summary
);

public record DeleteGiftCardsRequestDto(
    string? FilterPrefixOrQuery,
    bool OnlyAiGenerated = false,
    bool CommitNow = false
);

public record DeleteGiftCardsResultDto(
    string FilterApplied,
    int MatchedCount,
    int DeletedCount,
    decimal TotalBalanceAffected,
    bool Executed,
    List<string> SampleCardNumbers,
    string Summary
);

public record GiftCardRechargeRequestDto(
    string CardNumberOrQuery,
    decimal Amount,
    string PaymentMethod = "Cash",
    string? Notes = null,
    bool CommitNow = false
);

public record GiftCardRechargeResultDto(
    Guid? CardId,
    string CardNumber,
    string CustomerName,
    decimal PreviousBalance,
    decimal RechargeAmount,
    decimal NewBalance,
    bool Executed,
    string Summary
);

// ── 2. Company & Store Onboarding Draft DTOs ──────────────────────────────

public record OnboardingExtractRequestDto(
    string BusinessDescription,
    string? RawProductListText = null
);

public record OnboardingStoreDraftDto(
    string Code,
    string Name,
    string City,
    string Address,
    string Country,
    string Timezone
);

public record OnboardingProductDraftDto(
    string Name,
    string MasterSku,
    string PredictedCategory,
    float CategoryConfidence,
    decimal SuggestedPrice,
    int InitialStock
);

public record OnboardingDraftResultDto(
    string BusinessName,
    string SuggestedSlug,
    string ContactEmail,
    string Country,
    string Currency,
    int SuggestedStaffCount,
    List<OnboardingStoreDraftDto> Stores,
    List<string> Categories,
    List<string> SuggestedRoles,
    List<OnboardingProductDraftDto> Products,
    string Summary
);

// ── 3. Product Bulk Updates & Stock Requisition Draft DTOs ────────────────

public record BulkPriceUpdateDraftRequestDto(
    string? CategoryOrKeyword,
    decimal PercentageChange,
    bool ExcludeAnomalyItems = false
);

public record BulkPriceUpdateItemDraftDto(
    Guid VariantId,
    Guid ProductId,
    string ProductName,
    string CategoryName,
    string Sku,
    decimal CurrentPrice,
    decimal ProposedPrice,
    decimal ChangePercentage,
    bool IsAnomalyFlagged,
    string AnomalyNote
);

public record BulkPriceUpdateDraftResultDto(
    string FilterApplied,
    decimal PercentageChange,
    int TotalMatchedVariants,
    int AnomalyCount,
    List<BulkPriceUpdateItemDraftDto> Items,
    string Summary
);

public record ApplyBulkPriceUpdateRequestDto(
    List<BulkPriceUpdateItemLineDto> Updates
);

public record BulkPriceUpdateItemLineDto(
    Guid VariantId,
    decimal NewPrice
);

public record StockRequisitionDraftResultDto(
    Guid? StoreId,
    string StoreName,
    string DraftRequisitionNumber,
    int TotalAtRiskItems,
    decimal EstimatedTotalRestockCost,
    List<StockoutForecastItemDto> Items,
    string Summary
);

// ── 4. Multi-Store Performance & Operations DTOs ──────────────────────────

public record StorePerformanceComparisonItemDto(
    Guid StoreId,
    string StoreName,
    string City,
    int TransactionCount,
    decimal TotalRevenue,
    decimal AverageBasketSize,
    int LowStockCount,
    int Rank,
    string PerformanceBadge
);

public record StorePerformanceComparisonReportDto(
    string WinningStoreName,
    decimal WinningStoreRevenue,
    decimal TotalNetworkRevenue,
    int TotalNetworkTransactions,
    List<StorePerformanceComparisonItemDto> Stores,
    string AiInsightSummary
);

// ── 5. Live Tenant, Store & Network Directory DTOs ────────────────────────

public record TenantSummaryItemDto(
    Guid Id,
    string BusinessName,
    string Slug,
    string ContactEmail,
    string? ContactPhone,
    string Country,
    bool IsActive,
    int StoreCount,
    int StaffCount,
    DateTimeOffset CreatedAt
);

public record TenantDirectoryReportDto(
    int TotalTenants,
    int ActiveTenants,
    List<TenantSummaryItemDto> Tenants,
    string Summary
);

public record StoreDirectoryItemDto(
    Guid Id,
    Guid TenantId,
    string Code,
    string Name,
    string City,
    string Address,
    bool IsActive
);

public record StoreDirectoryReportDto(
    int TotalStores,
    List<StoreDirectoryItemDto> Stores,
    string Summary
);

public record RetailNetworkOverviewDto(
    int TotalTenants,
    int TotalStores,
    int TotalProducts,
    int TotalCategories,
    int TotalCustomers,
    int TotalStaff,
    int TotalGiftCards,
    List<string> SampleTenants,
    List<string> SampleProducts,
    string Summary
);

// ── 6. Gift Card Balances & Interactive Product/Category/Inventory DTOs ───

public record GiftCardBalanceListDto(
    int TotalCards,
    int ActiveCards,
    int InactiveCards,
    decimal TotalStoredBalance,
    List<PrintableGiftCardItemDto> Cards,
    string Summary
);

public record AiCreateProductRequestDto(
    string? Name,
    decimal? SellingPrice,
    decimal? CostPrice = null,
    string? CategoryName = null,
    string? MasterSku = null,
    string? Barcode = null,
    string? Brand = null,
    int? InitialStockQuantity = null,
    Guid? StoreId = null,
    Guid? TenantId = null,
    bool CommitNow = false
);

public record AiCreateProductResultDto(
    bool IsComplete,
    bool WasCreated,
    List<string> MissingFields,
    Guid? CreatedProductId,
    Guid? CreatedVariantId,
    string? Name,
    string? MasterSku,
    string? Barcode,
    string? PredictedCategory,
    Guid? CategoryId,
    decimal? SellingPrice,
    decimal? CostPrice,
    int? InitialStockQuantity,
    Guid? StoreId,
    string? StoreName,
    string PromptQuestionOrSummary
);

public record AiCreateCategoryRequestDto(
    string? Name,
    Guid? TenantId = null,
    bool CommitNow = false
);

public record AiCreateCategoryResultDto(
    bool IsComplete,
    bool WasCreated,
    Guid? CategoryId,
    string? Name,
    string? Slug,
    string Summary
);

public record InventoryStockItemDto(
    Guid InventoryId,
    Guid VariantId,
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid StoreId,
    string StoreName,
    int QuantityOnHand,
    int QuantityReserved,
    int QuantityAvailable,
    int ReorderPoint,
    string Status
);

public record InventoryLedgerReportDto(
    int TotalRecords,
    int TotalUnitsAvailable,
    int LowStockCount,
    int OutOfStockCount,
    List<InventoryStockItemDto> Items,
    string Summary
);

public record AiInventoryUpdateRequestDto(
    string? ProductNameOrSku,
    int? Quantity,
    string Mode = "Add",
    Guid? StoreId = null,
    Guid? TenantId = null,
    bool CommitNow = false
);

public record AiInventoryUpdateResultDto(
    bool IsComplete,
    bool WasUpdated,
    List<string> MissingFields,
    Guid? VariantId,
    string? ProductName,
    Guid? StoreId,
    string? StoreName,
    int PreviousQuantity,
    int NewQuantity,
    List<string> AvailableProductsHint,
    string PromptQuestionOrSummary
);
