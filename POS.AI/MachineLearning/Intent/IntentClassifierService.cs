using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Microsoft.ML.Data;
using POS.AI.Configuration;
using POS.AI.Models;

namespace POS.AI.MachineLearning.Intent;

public class RetailIntentInput
{
    public string PromptText { get; set; } = string.Empty;
    public string IntentLabel { get; set; } = string.Empty;
}

public class RetailIntentPrediction
{
    [ColumnName("PredictedLabel")]
    public string PredictedIntent { get; set; } = string.Empty;

    [ColumnName("Score")]
    public float[] Scores { get; set; } = [];
}

public record IntentPredictionResult(string Intent, float Confidence);

public interface IIntentClassifierService
{
    MlModelStatusDto GetStatus();
    Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default);
    Task<IntentPredictionResult> PredictIntentAsync(string prompt, CancellationToken cancellationToken = default);
}

public class IntentClassifierService : IIntentClassifierService
{
    private readonly MLContext _mlContext;
    private readonly AiSettings _settings;
    private readonly ILogger<IntentClassifierService> _logger;

    private static readonly object ModelLock = new();
    private static ITransformer? _loadedModel;
    private static DateTimeOffset? _lastTrainedAt;
    private static double? _lastMicroAccuracy;
    private static int? _lastSampleCount;

    public IntentClassifierService(
        IOptions<AiSettings> settings,
        ILogger<IntentClassifierService> logger)
    {
        _mlContext = new MLContext(seed: 42);
        _settings = settings.Value;
        _logger = logger;
    }

    private string GetModelPath()
    {
        var dir = Path.IsPathRooted(_settings.ModelsDirectory)
            ? _settings.ModelsDirectory
            : Path.Combine(AppContext.BaseDirectory, _settings.ModelsDirectory);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "intent-classifier.zip");
    }

    public MlModelStatusDto GetStatus()
    {
        var path = GetModelPath();
        var exists = File.Exists(path);
        var lastWrite = exists ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : _lastTrainedAt;

        return new MlModelStatusDto(
            ModelKey: "intent-classifier",
            DisplayName: "Retail Command Intent Classifier (NLP)",
            EngineType: "ML.NET SdcaMaximumEntropy + FeaturizeText",
            IsTrained: exists || _loadedModel != null,
            ArtifactPath: path,
            LastTrainedAt: _lastTrainedAt ?? lastWrite,
            PrimaryMetricValue: _lastMicroAccuracy,
            PrimaryMetricName: "MicroAccuracy",
            TrainedSampleCount: _lastSampleCount
        );
    }

    public Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default)
    {
        var samples = GetRetailCommandDataset();
        var dataView = _mlContext.Data.LoadFromEnumerable(samples);

        var pipeline = _mlContext.Transforms.Conversion.MapValueToKey("Label", nameof(RetailIntentInput.IntentLabel))
            .Append(_mlContext.Transforms.Text.FeaturizeText("Features", nameof(RetailIntentInput.PromptText)))
            .Append(_mlContext.MulticlassClassification.Trainers.SdcaMaximumEntropy(
                labelColumnName: "Label",
                featureColumnName: "Features",
                l2Regularization: 0.001f,
                l1Regularization: 0f,
                maximumNumberOfIterations: 120))
            .Append(_mlContext.Transforms.Conversion.MapKeyToValue("PredictedLabel", "PredictedLabel"));

        var trainedModel = pipeline.Fit(dataView);
        var predictions = trainedModel.Transform(dataView);
        var metrics = _mlContext.MulticlassClassification.Evaluate(predictions, labelColumnName: "Label");

        var modelPath = GetModelPath();
        lock (ModelLock)
        {
            _mlContext.Model.Save(trainedModel, dataView.Schema, modelPath);
            _loadedModel = trainedModel;
            _lastTrainedAt = DateTimeOffset.UtcNow;
            _lastMicroAccuracy = Math.Round(metrics.MicroAccuracy, 4);
            _lastSampleCount = samples.Count;
        }

        _logger.LogInformation(
            "ML.NET Retail Intent Classifier trained on {Count} command samples. MicroAccuracy: {Acc:P2}. Saved to {Path}",
            samples.Count, metrics.MicroAccuracy, modelPath);

        return Task.FromResult(new MlTrainingResultDto(
            ModelKey: "intent-classifier",
            ArtifactPath: modelPath,
            TrainingSamples: samples.Count,
            MicroAccuracy: Math.Round(metrics.MicroAccuracy, 4),
            MacroAccuracy: Math.Round(metrics.MacroAccuracy, 4),
            LogLoss: Math.Round(metrics.LogLoss, 4),
            TrainedAt: _lastTrainedAt.Value,
            Summary: $"Trained ML.NET Retail Intent Classifier on {samples.Count} command phrases ({metrics.MicroAccuracy:P1} accuracy)."
        ));
    }

    public async Task<IntentPredictionResult> PredictIntentAsync(string prompt, CancellationToken cancellationToken = default)
    {
        await EnsureModelLoadedAsync(cancellationToken);

        RetailIntentPrediction pred;
        lock (ModelLock)
        {
            using var engine = _mlContext.Model.CreatePredictionEngine<RetailIntentInput, RetailIntentPrediction>(_loadedModel!);
            pred = engine.Predict(new RetailIntentInput { PromptText = prompt ?? string.Empty });
        }

        var confidence = pred.Scores is { Length: > 0 } ? pred.Scores.Max() : 0f;
        return new IntentPredictionResult(pred.PredictedIntent, (float)Math.Round(confidence, 4));
    }

    private async Task EnsureModelLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loadedModel != null)
            return;

        var path = GetModelPath();
        if (File.Exists(path))
        {
            lock (ModelLock)
            {
                if (_loadedModel == null)
                {
                    _loadedModel = _mlContext.Model.Load(path, out _);
                    return;
                }
            }
        }

        await TrainModelAsync(cancellationToken);
    }

    private static List<RetailIntentInput> GetRetailCommandDataset() =>
    [
        // GiftCardFreeze
        new() { PromptText = "GC-MAI-620001 freeze the card with this number", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "freeze card GC-8842 right now", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "lock this giftcard GC-LAG-1001", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "suspend and block card GC-001", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "deactivate gift card GC-5521 immediately", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "disable card number GC-9921", IntentLabel = "GiftCardFreeze" },
        new() { PromptText = "pause giftcard GC-1100", IntentLabel = "GiftCardFreeze" },

        // GiftCardUnfreeze
        new() { PromptText = "unfreeze card GC-MAI-620001", IntentLabel = "GiftCardUnfreeze" },
        new() { PromptText = "unlock this gift card GC-8842", IntentLabel = "GiftCardUnfreeze" },
        new() { PromptText = "reactivate giftcard GC-001", IntentLabel = "GiftCardUnfreeze" },
        new() { PromptText = "enable card GC-LAG-002 again", IntentLabel = "GiftCardUnfreeze" },
        new() { PromptText = "unblock gift card GC-7712", IntentLabel = "GiftCardUnfreeze" },

        // GiftCardRecharge
        new() { PromptText = "top up card GC-MAI-620001 with 10k", IntentLabel = "GiftCardRecharge" },
        new() { PromptText = "recharge giftcard GC-8842 with 5000 naira", IntentLabel = "GiftCardRecharge" },
        new() { PromptText = "load 20,000 naira onto card GC-001", IntentLabel = "GiftCardRecharge" },
        new() { PromptText = "fund gift card GC-100 with 15k", IntentLabel = "GiftCardRecharge" },
        new() { PromptText = "add 5000 balance to existing card GC-MAI-620001", IntentLabel = "GiftCardRecharge" },

        // GiftCardDelete
        new() { PromptText = "delete the whole card that start with GC-MAI", IntentLabel = "GiftCardDelete" },
        new() { PromptText = "delete all cards you created", IntentLabel = "GiftCardDelete" },
        new() { PromptText = "remove giftcards starting with GC-LAG", IntentLabel = "GiftCardDelete" },
        new() { PromptText = "purge card GC-MAI-620001", IntentLabel = "GiftCardDelete" },

        // GiftCardCreate
        new() { PromptText = "create a giftcard for anonymous user and put 10k balance", IntentLabel = "GiftCardCreate" },
        new() { PromptText = "issue 1000 gift cards at 5000 each ready to print", IntentLabel = "GiftCardCreate" },
        new() { PromptText = "setup 2 cards with 50k balance each", IntentLabel = "GiftCardCreate" },
        new() { PromptText = "generate 20 new gift cards", IntentLabel = "GiftCardCreate" },

        // GiftCardBalance
        new() { PromptText = "can you check the balance of each gift card for me", IntentLabel = "GiftCardBalance" },
        new() { PromptText = "how many giftcard do we have active and inactive", IntentLabel = "GiftCardBalance" },
        new() { PromptText = "list all gift cards and their balances", IntentLabel = "GiftCardBalance" },
        new() { PromptText = "show status of all cards", IntentLabel = "GiftCardBalance" },

        // ProductCreate
        new() { PromptText = "create a new product", IntentLabel = "ProductCreate" },
        new() { PromptText = "add a product called Peak Milk selling price 4500", IntentLabel = "ProductCreate" },
        new() { PromptText = "register new catalog item", IntentLabel = "ProductCreate" },

        // InventoryCheck
        new() { PromptText = "check current inventory levels", IntentLabel = "InventoryCheck" },
        new() { PromptText = "show stock on hand across stores", IntentLabel = "InventoryCheck" },
        new() { PromptText = "how many units do we have in stock", IntentLabel = "InventoryCheck" },

        // InventoryUpdate
        new() { PromptText = "add 50 units of Peak Milk to inventory", IntentLabel = "InventoryUpdate" },
        new() { PromptText = "restock store inventory", IntentLabel = "InventoryUpdate" },
        new() { PromptText = "update stock quantity for product", IntentLabel = "InventoryUpdate" },

        // StoreAnalytics
        new() { PromptText = "compare transactions and tell me which store does better", IntentLabel = "StoreAnalytics" },
        new() { PromptText = "show store sales revenue comparison", IntentLabel = "StoreAnalytics" },
        new() { PromptText = "which branch is performing best", IntentLabel = "StoreAnalytics" },

        // TenantDirectory
        new() { PromptText = "can I see the list of company or tenant registered on this app", IntentLabel = "TenantDirectory" },
        new() { PromptText = "show all registered tenants", IntentLabel = "TenantDirectory" },
        new() { PromptText = "list registered companies", IntentLabel = "TenantDirectory" },

        // Greeting
        new() { PromptText = "hello", IntentLabel = "Greeting" },
        new() { PromptText = "hi there good afternoon", IntentLabel = "Greeting" },
        new() { PromptText = "hey how are you doing", IntentLabel = "Greeting" },
        new() { PromptText = "thanks for your help", IntentLabel = "Greeting" }
    ];
}
