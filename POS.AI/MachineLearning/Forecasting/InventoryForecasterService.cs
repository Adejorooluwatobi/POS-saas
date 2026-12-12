using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Microsoft.ML.Data;
using POS.AI.Configuration;
using POS.AI.Models;
using POS.Domain.Enums;
using POS.Domain.Repositories;

namespace POS.AI.MachineLearning.Forecasting;

public class DemandForecastInput
{
    public float Recent7DayAvgSales { get; set; }
    public float Recent30DayAvgSales { get; set; }
    public float ReorderPoint { get; set; }
    public float UnitPriceNormalized { get; set; }
    public float MomentumRatio { get; set; }
    public float NextDailyDemandLabel { get; set; }
}

public class DemandForecastPrediction
{
    [ColumnName("Score")]
    public float PredictedDailyDemand { get; set; }
}

public interface IInventoryForecasterService
{
    MlModelStatusDto GetStatus();
    Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default);
    Task<StockoutForecastReportDto> ForecastStockoutsAsync(Guid? storeId = null, CancellationToken cancellationToken = default);
}

public class InventoryForecasterService : IInventoryForecasterService
{
    private readonly MLContext _mlContext;
    private readonly IInventoryRepository _inventoryRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly AiSettings _settings;
    private readonly ILogger<InventoryForecasterService> _logger;

    private static readonly object ModelLock = new();
    private static ITransformer? _loadedModel;
    private static DateTimeOffset? _lastTrainedAt;
    private static double? _lastRSquared;
    private static int? _lastSampleCount;

    public InventoryForecasterService(
        IInventoryRepository inventoryRepository,
        ITransactionRepository transactionRepository,
        IOptions<AiSettings> settings,
        ILogger<InventoryForecasterService> logger)
    {
        _mlContext = new MLContext(seed: 42);
        _inventoryRepository = inventoryRepository;
        _transactionRepository = transactionRepository;
        _settings = settings.Value;
        _logger = logger;
    }

    private string GetModelPath()
    {
        var dir = Path.IsPathRooted(_settings.ModelsDirectory)
            ? _settings.ModelsDirectory
            : Path.Combine(AppContext.BaseDirectory, _settings.ModelsDirectory);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "demand-forecaster.zip");
    }

    public MlModelStatusDto GetStatus()
    {
        var path = GetModelPath();
        var exists = File.Exists(path);
        var lastWrite = exists ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : _lastTrainedAt;

        return new MlModelStatusDto(
            ModelKey: "demand-forecaster",
            DisplayName: "Inventory Demand & Stockout Forecaster",
            EngineType: "ML.NET Sdca Regression + Velocity Features",
            IsTrained: exists || _loadedModel != null,
            ArtifactPath: path,
            LastTrainedAt: _lastTrainedAt ?? lastWrite,
            PrimaryMetricValue: _lastRSquared,
            PrimaryMetricName: "RSquared",
            TrainedSampleCount: _lastSampleCount
        );
    }

    public async Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default)
    {
        var samples = new List<DemandForecastInput>(GenerateSyntheticRetailVelocityDataset());

        try
        {
            var cutoff30 = DateTimeOffset.UtcNow.AddDays(-30);
            var cutoff7 = DateTimeOffset.UtcNow.AddDays(-7);

            var recentSales = await _transactionRepository.GetQueryable()
                .Where(t => t.Status == TransactionStatus.Completed && t.CreatedAt >= cutoff30)
                .SelectMany(t => t.Items.Where(i => !i.IsVoided && i.VariantId != null)
                    .Select(i => new
                    {
                        VariantId = i.VariantId!.Value,
                        t.CreatedAt,
                        Qty = (float)i.Quantity,
                        Price = (float)i.UnitPrice
                    }))
                .ToListAsync(cancellationToken);

            var grouped = recentSales.GroupBy(x => x.VariantId);
            foreach (var g in grouped)
            {
                var avg30 = g.Sum(x => x.Qty) / 30f;
                var avg7 = g.Where(x => x.CreatedAt >= cutoff7).Sum(x => x.Qty) / 7f;
                var avgPrice = g.Average(x => x.Price);
                var momentum = avg30 > 0.05f ? avg7 / avg30 : 1.0f;
                var target = (avg7 * 0.65f) + (avg30 * 0.35f);

                samples.Add(new DemandForecastInput
                {
                    Recent7DayAvgSales = avg7,
                    Recent30DayAvgSales = avg30,
                    ReorderPoint = Math.Max(5f, avg30 * 5f),
                    UnitPriceNormalized = Math.Clamp(avgPrice / 10000f, 0.01f, 100f),
                    MomentumRatio = Math.Clamp(momentum, 0.2f, 4.0f),
                    NextDailyDemandLabel = Math.Max(0.1f, target)
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not query live transaction history during ML.NET forecaster training; using baseline retail dataset.");
        }

        var dataView = _mlContext.Data.LoadFromEnumerable(samples);

        var pipeline = _mlContext.Transforms.Concatenate(
                "Features",
                nameof(DemandForecastInput.Recent7DayAvgSales),
                nameof(DemandForecastInput.Recent30DayAvgSales),
                nameof(DemandForecastInput.ReorderPoint),
                nameof(DemandForecastInput.UnitPriceNormalized),
                nameof(DemandForecastInput.MomentumRatio))
            .Append(_mlContext.Transforms.NormalizeMinMax("Features"))
            .Append(_mlContext.Regression.Trainers.Sdca(
                labelColumnName: nameof(DemandForecastInput.NextDailyDemandLabel),
                featureColumnName: "Features",
                maximumNumberOfIterations: 80));

        var trainedModel = pipeline.Fit(dataView);
        var predictions = trainedModel.Transform(dataView);
        var metrics = _mlContext.Regression.Evaluate(
            predictions,
            labelColumnName: nameof(DemandForecastInput.NextDailyDemandLabel));

        var modelPath = GetModelPath();
        lock (ModelLock)
        {
            _mlContext.Model.Save(trainedModel, dataView.Schema, modelPath);
            _loadedModel = trainedModel;
            _lastTrainedAt = DateTimeOffset.UtcNow;
            _lastRSquared = Math.Round(Math.Max(0, metrics.RSquared), 4);
            _lastSampleCount = samples.Count;
        }

        _logger.LogInformation(
            "ML.NET Inventory Forecaster trained on {Count} samples. R2: {R2:F4}, RMSE: {Rmse:F4}. Saved to {Path}",
            samples.Count, metrics.RSquared, metrics.RootMeanSquaredError, modelPath);

        return new MlTrainingResultDto(
            ModelKey: "demand-forecaster",
            ArtifactPath: modelPath,
            TrainingSamples: samples.Count,
            MicroAccuracy: Math.Round(Math.Max(0, metrics.RSquared), 4),
            MacroAccuracy: Math.Round(Math.Max(0, 1.0 - metrics.MeanAbsoluteError / 10.0), 4),
            LogLoss: Math.Round(metrics.RootMeanSquaredError, 4),
            TrainedAt: _lastTrainedAt.Value,
            Summary: $"Trained ML.NET Demand Forecaster on {samples.Count} velocity records (R² = {metrics.RSquared:F3}, RMSE = {metrics.RootMeanSquaredError:F3})."
        );
    }

    public async Task<StockoutForecastReportDto> ForecastStockoutsAsync(
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureModelLoadedAsync(cancellationToken);

        List<POS.Domain.Entities.Inventory> inventories;
        Dictionary<(Guid StoreId, Guid VariantId), (float Avg30, float Avg7)> salesLookup = new();

        try
        {
            var invQuery = _inventoryRepository.GetQueryable()
                .Include(i => i.Store)
                .Include(i => i.Variant)
                    .ThenInclude(v => v.Product)
                .AsQueryable();

            if (storeId.HasValue)
            {
                invQuery = invQuery.Where(i => i.StoreId == storeId.Value);
            }

            inventories = invQuery is IAsyncEnumerable<POS.Domain.Entities.Inventory>
                ? await invQuery.Take(250).ToListAsync(cancellationToken)
                : invQuery.Take(250).ToList();

            var cutoff30 = DateTimeOffset.UtcNow.AddDays(-30);
            var cutoff7 = DateTimeOffset.UtcNow.AddDays(-7);

            var txQuery = _transactionRepository.GetQueryable()
                .Where(t => t.Status == TransactionStatus.Completed && t.CreatedAt >= cutoff30);

            if (storeId.HasValue)
            {
                txQuery = txQuery.Where(t => t.StoreId == storeId.Value);
            }

            var projectedQuery = txQuery
                .SelectMany(t => t.Items.Where(i => !i.IsVoided && i.VariantId != null)
                    .Select(i => new
                    {
                        t.StoreId,
                        VariantId = i.VariantId!.Value,
                        t.CreatedAt,
                        Qty = (float)i.Quantity
                    }));

            var salesByVariantStore = projectedQuery is IAsyncEnumerable<object>
                ? await projectedQuery.ToListAsync(cancellationToken)
                : projectedQuery.ToList();

            salesLookup = salesByVariantStore
                .GroupBy(x => (x.StoreId, x.VariantId))
                .ToDictionary(
                    g => g.Key,
                    g => (
                        Avg30: g.Sum(x => x.Qty) / 30f,
                        Avg7: g.Where(x => x.CreatedAt >= cutoff7).Sum(x => x.Qty) / 7f
                    ));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Inventory query ran in offline/test mode.");
            inventories = [];
        }

        var results = new List<StockoutForecastItemDto>();

        lock (ModelLock)
        {
            using var engine = _mlContext.Model.CreatePredictionEngine<DemandForecastInput, DemandForecastPrediction>(_loadedModel!);

            foreach (var inv in inventories)
            {
                var available = Math.Max(0, inv.QuantityOnHand - inv.QuantityReserved);
                var reorderPoint = inv.ReorderPoint > 0 ? inv.ReorderPoint : (inv.Variant?.LowStockThreshold ?? 10);
                var hasSales = salesLookup.TryGetValue((inv.StoreId, inv.VariantId), out var velocity);

                // Fallback heuristic baseline if a brand-new item has no historical sales yet
                var avg30 = hasSales && velocity.Avg30 > 0 ? velocity.Avg30 : Math.Max(0.8f, reorderPoint / 7f);
                var avg7 = hasSales && velocity.Avg7 > 0 ? velocity.Avg7 : avg30;
                var basePrice = (float)(inv.Variant?.BasePrice ?? 1500m);

                var pred = engine.Predict(new DemandForecastInput
                {
                    Recent7DayAvgSales = avg7,
                    Recent30DayAvgSales = avg30,
                    ReorderPoint = reorderPoint,
                    UnitPriceNormalized = Math.Clamp(basePrice / 10000f, 0.01f, 100f),
                    MomentumRatio = avg30 > 0.05f ? Math.Clamp(avg7 / avg30, 0.2f, 4.0f) : 1.0f
                });

                var dailyBurn = Math.Max(0.25f, (float)Math.Round(pred.PredictedDailyDemand, 2));
                var daysLeft = (float)Math.Round(available / dailyBurn, 1);

                string riskLevel;
                if (available <= reorderPoint || daysLeft <= 3.5f)
                    riskLevel = "Critical";
                else if (daysLeft <= 7.5f)
                    riskLevel = "Warning";
                else
                    riskLevel = "Healthy";

                // Target 14 days of stock coverage
                var targetStock = (int)Math.Ceiling(dailyBurn * 14);
                var recommendedReorder = Math.Max(
                    inv.ReorderQty > 0 ? inv.ReorderQty : 10,
                    Math.Max(0, targetStock - available));

                var unitCost = inv.Variant?.CostPrice ?? (inv.Variant?.BasePrice * 0.75m ?? 1000m);

                results.Add(new StockoutForecastItemDto(
                    VariantId: inv.VariantId,
                    ProductId: inv.Variant?.ProductId ?? Guid.Empty,
                    ProductName: inv.Variant?.Product?.Name ?? inv.Variant?.Sku ?? "Unknown Product",
                    Sku: inv.Variant?.Sku ?? "N/A",
                    StoreId: inv.StoreId,
                    StoreName: inv.Store?.Name ?? "Store",
                    QuantityAvailable: available,
                    ReorderPoint: reorderPoint,
                    PredictedDailySales: dailyBurn,
                    EstimatedDaysUntilStockout: daysLeft,
                    RiskLevel: riskLevel,
                    RecommendedReorderQty: recommendedReorder,
                    EstimatedRestockCost: Math.Round(recommendedReorder * unitCost, 2)
                ));
            }
        }

        var ordered = results
            .OrderBy(r => r.EstimatedDaysUntilStockout)
            .ThenBy(r => r.QuantityAvailable)
            .ToList();

        return new StockoutForecastReportDto(
            StoreId: storeId,
            GeneratedAt: DateTimeOffset.UtcNow,
            ModelStatus: "ML.NET (demand-forecaster.zip)",
            TotalItemsAnalyzed: ordered.Count,
            CriticalRiskCount: ordered.Count(x => x.RiskLevel == "Critical"),
            WarningRiskCount: ordered.Count(x => x.RiskLevel == "Warning"),
            Items: ordered
        );
    }

    private async Task EnsureModelLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loadedModel != null)
            return;

        var modelPath = GetModelPath();
        if (File.Exists(modelPath))
        {
            lock (ModelLock)
            {
                if (_loadedModel == null)
                {
                    _loadedModel = _mlContext.Model.Load(modelPath, out _);
                    return;
                }
            }
        }

        await TrainModelAsync(cancellationToken);
    }

    private static List<DemandForecastInput> GenerateSyntheticRetailVelocityDataset()
    {
        var list = new List<DemandForecastInput>(120);
        var rng = new Random(42);

        for (var i = 0; i < 120; i++)
        {
            var avg30 = (float)(0.5 + rng.NextDouble() * 25.0);
            var momentum = (float)(0.6 + rng.NextDouble() * 1.4);
            var avg7 = avg30 * momentum;
            var reorderPt = (float)Math.Round(avg30 * 5.0);
            var priceNorm = (float)(0.05 + rng.NextDouble() * 5.0);
            var label = (avg7 * 0.65f) + (avg30 * 0.35f) + (reorderPt * 0.01f);

            list.Add(new DemandForecastInput
            {
                Recent7DayAvgSales = avg7,
                Recent30DayAvgSales = avg30,
                ReorderPoint = reorderPt,
                UnitPriceNormalized = priceNorm,
                MomentumRatio = momentum,
                NextDailyDemandLabel = Math.Max(0.1f, label)
            });
        }

        return list;
    }
}
