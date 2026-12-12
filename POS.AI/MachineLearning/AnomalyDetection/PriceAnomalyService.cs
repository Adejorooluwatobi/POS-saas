using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML;
using Microsoft.ML.Data;
using POS.AI.Models;

namespace POS.AI.MachineLearning.AnomalyDetection;

public class PricePointData
{
    public float Value { get; set; }
}

public class PriceSpikePrediction
{
    [VectorType(3)]
    public double[] Prediction { get; set; } = [];
}

public interface IPriceAnomalyService
{
    PriceAnomalyCheckResultDto CheckPriceAnomaly(PriceAnomalyCheckRequestDto request);
}

public class PriceAnomalyService : IPriceAnomalyService
{
    private readonly MLContext _mlContext;

    public PriceAnomalyService()
    {
        _mlContext = new MLContext(seed: 42);
    }

    public PriceAnomalyCheckResultDto CheckPriceAnomaly(PriceAnomalyCheckRequestDto request)
    {
        var baseline = request.CurrentOrHistoricalPrice > 0
            ? request.CurrentOrHistoricalPrice
            : (request.HistoricalPriceSeries?.LastOrDefault() ?? request.ProposedPrice);

        if (baseline <= 0)
        {
            return new PriceAnomalyCheckResultDto(
                ProductName: request.ProductName,
                BaselinePrice: baseline,
                ProposedPrice: request.ProposedPrice,
                ChangePercentage: 0m,
                IsAnomaly: false,
                Severity: "None",
                AnomalyScore: 0,
                PValue: 1.0,
                Explanation: "No prior price baseline to compare against."
            );
        }

        var changePct = Math.Round(((request.ProposedPrice - baseline) / baseline) * 100m, 2);
        var absChangePct = Math.Abs(changePct);

        // Build a time series of at least 16 points ending with the proposed price for ML.NET IID Spike Detection
        var series = new List<PricePointData>();
        if (request.HistoricalPriceSeries != null && request.HistoricalPriceSeries.Count >= 8)
        {
            series.AddRange(request.HistoricalPriceSeries.Select(p => new PricePointData { Value = (float)p }));
        }
        else
        {
            var baseFloat = (float)baseline;
            float[] jitter = [-0.01f, 0.01f, 0.0f, -0.005f, 0.005f, 0.0f, 0.01f, -0.01f, 0.0f, 0.005f, -0.005f, 0.0f, 0.01f, -0.01f, 0.0f];
            foreach (var j in jitter)
            {
                series.Add(new PricePointData { Value = baseFloat * (1f + j) });
            }
        }

        series.Add(new PricePointData { Value = (float)request.ProposedPrice });

        var dataView = _mlContext.Data.LoadFromEnumerable(series);
        var pvalueHistoryLength = Math.Max(4, series.Count / 2);

        var pipeline = _mlContext.Transforms.DetectIidSpike(
            outputColumnName: nameof(PriceSpikePrediction.Prediction),
            inputColumnName: nameof(PricePointData.Value),
            confidence: 95.0,
            pvalueHistoryLength: pvalueHistoryLength);

        var transformed = pipeline.Fit(dataView).Transform(dataView);
        var predictions = _mlContext.Data.CreateEnumerable<PriceSpikePrediction>(transformed, reuseRowObject: false).ToList();
        var lastPred = predictions.LastOrDefault()?.Prediction ?? [0, (double)request.ProposedPrice, 0.5];

        var mlAlert = lastPred.Length > 0 && lastPred[0] == 1;
        var mlScore = lastPred.Length > 1 ? Math.Round(lastPred[1], 2) : (double)request.ProposedPrice;
        var pValue = lastPred.Length > 2 ? Math.Round(lastPred[2], 6) : 0.5;

        // Combine ML.NET IID Spike alert with practical retail thresholds (>35% jump/drop)
        var isAnomaly = (mlAlert && absChangePct >= 25m) || absChangePct >= 40m;
        var severity = absChangePct >= 100m
            ? "Critical (Possible Typo / 2x+ Jump)"
            : (isAnomaly ? "Warning (Unusual Price Spike)" : "Normal");

        var explanation = isAnomaly
            ? $"ML.NET DetectIidSpike flagged {request.ProductName}: price changed by {changePct:+#.##;-#.##;0}% (from {baseline:N2} to {request.ProposedPrice:N2}, p-value={pValue:F4}). Verify this is not a data-entry typo."
            : $"Price change of {changePct:+#.##;-#.##;0}% is within normal retail bounds (p-value={pValue:F4}).";

        return new PriceAnomalyCheckResultDto(
            ProductName: request.ProductName,
            BaselinePrice: baseline,
            ProposedPrice: request.ProposedPrice,
            ChangePercentage: changePct,
            IsAnomaly: isAnomaly,
            Severity: severity,
            AnomalyScore: mlScore,
            PValue: pValue,
            Explanation: explanation
        );
    }
}
