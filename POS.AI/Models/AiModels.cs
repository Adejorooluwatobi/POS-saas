using System;
using System.Collections.Generic;

namespace POS.AI.Models;

public record AiSystemStatusDto(
    string ActiveProvider,
    string ActiveModel,
    bool HasApiKeyConfigured,
    bool ZeroLocalRamMode,
    List<AiProviderOptionDto> AvailableProviders,
    List<MlModelStatusDto> MlModels,
    bool IsFailoverActive = false,
    string? EffectiveProvider = null,
    string? FailoverReason = null,
    List<string>? FallbackChain = null,
    bool AllCloudQuotasExhausted = false
);

public record AiProviderOptionDto(
    string Name,
    string DefaultModel,
    string Endpoint,
    bool IsFreeTier,
    bool ZeroLocalRam,
    bool IsConfigured,
    bool IsActive,
    string Notes,
    bool IsQuotaExhausted = false,
    DateTimeOffset? QuotaCooldownUntil = null,
    string? QuotaStatusMessage = null
);

public record MlModelStatusDto(
    string ModelKey,
    string DisplayName,
    string EngineType,
    bool IsTrained,
    string ArtifactPath,
    DateTimeOffset? LastTrainedAt,
    double? PrimaryMetricValue,
    string PrimaryMetricName,
    int? TrainedSampleCount
);

public record MlTrainingResultDto(
    string ModelKey,
    string ArtifactPath,
    int TrainingSamples,
    double MicroAccuracy,
    double MacroAccuracy,
    double LogLoss,
    DateTimeOffset TrainedAt,
    string Summary
);

public record CategoryPredictionRequestDto(
    string ProductName,
    string? Description = null,
    string? Brand = null
);

public record CategoryPredictionScoreDto(
    string CategoryName,
    float Confidence
);

public record CategoryPredictionResultDto(
    string ProductName,
    string PredictedCategory,
    Guid? MatchedTenantCategoryId,
    float Confidence,
    List<CategoryPredictionScoreDto> TopCandidates,
    string EngineUsed
);

public record StockoutForecastItemDto(
    Guid VariantId,
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid StoreId,
    string StoreName,
    int QuantityAvailable,
    int ReorderPoint,
    float PredictedDailySales,
    float EstimatedDaysUntilStockout,
    string RiskLevel,
    int RecommendedReorderQty,
    decimal EstimatedRestockCost
);

public record StockoutForecastReportDto(
    Guid? StoreId,
    DateTimeOffset GeneratedAt,
    string ModelStatus,
    int TotalItemsAnalyzed,
    int CriticalRiskCount,
    int WarningRiskCount,
    List<StockoutForecastItemDto> Items
);

public record PriceAnomalyCheckRequestDto(
    Guid? ProductId,
    string ProductName,
    decimal CurrentOrHistoricalPrice,
    decimal ProposedPrice,
    List<decimal>? HistoricalPriceSeries = null
);

public record PriceAnomalyCheckResultDto(
    string ProductName,
    decimal BaselinePrice,
    decimal ProposedPrice,
    decimal ChangePercentage,
    bool IsAnomaly,
    string Severity,
    double AnomalyScore,
    double PValue,
    string Explanation
);
