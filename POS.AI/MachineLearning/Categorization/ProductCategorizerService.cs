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
using POS.Domain.Repositories;

namespace POS.AI.MachineLearning.Categorization;

public class ProductCategoryInput
{
    public string ProductText { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
}

public class ProductCategoryPrediction
{
    [ColumnName("PredictedLabel")]
    public string PredictedCategory { get; set; } = string.Empty;

    [ColumnName("Score")]
    public float[] Scores { get; set; } = [];
}

public interface IProductCategorizerService
{
    MlModelStatusDto GetStatus();
    Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default);
    Task<CategoryPredictionResultDto> PredictCategoryAsync(CategoryPredictionRequestDto request, CancellationToken cancellationToken = default);
}

public class ProductCategorizerService : IProductCategorizerService
{
    private readonly MLContext _mlContext;
    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly AiSettings _settings;
    private readonly ILogger<ProductCategorizerService> _logger;

    private static readonly object ModelLock = new();
    private static ITransformer? _loadedModel;
    private static DataViewSchema? _loadedSchema;
    private static string[] _labelNames = [];
    private static DateTimeOffset? _lastTrainedAt;
    private static double? _lastMicroAccuracy;
    private static int? _lastSampleCount;

    public ProductCategorizerService(
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        IOptions<AiSettings> settings,
        ILogger<ProductCategorizerService> logger)
    {
        _mlContext = new MLContext(seed: 42);
        _productRepository = productRepository;
        _categoryRepository = categoryRepository;
        _settings = settings.Value;
        _logger = logger;
    }

    private string GetModelPath()
    {
        var dir = Path.IsPathRooted(_settings.ModelsDirectory)
            ? _settings.ModelsDirectory
            : Path.Combine(AppContext.BaseDirectory, _settings.ModelsDirectory);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "product-categorizer.zip");
    }

    public MlModelStatusDto GetStatus()
    {
        var path = GetModelPath();
        var exists = File.Exists(path);
        var lastWrite = exists ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : _lastTrainedAt;

        return new MlModelStatusDto(
            ModelKey: "product-categorizer",
            DisplayName: "Product Auto-Categorizer (Text Classification)",
            EngineType: "ML.NET SdcaMaximumEntropy + FeaturizeText",
            IsTrained: exists || _loadedModel != null,
            ArtifactPath: path,
            LastTrainedAt: _lastTrainedAt ?? lastWrite,
            PrimaryMetricValue: _lastMicroAccuracy,
            PrimaryMetricName: "MicroAccuracy",
            TrainedSampleCount: _lastSampleCount
        );
    }

    public async Task<MlTrainingResultDto> TrainModelAsync(CancellationToken cancellationToken = default)
    {
        var trainingSamples = new List<ProductCategoryInput>(GetCuratedRetailDataset());

        try
        {
            var dbProducts = await _productRepository.GetQueryable()
                .Include(p => p.Category)
                .Where(p => p.Category != null && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => new ProductCategoryInput
                {
                    ProductText = $"{p.Name} {p.Brand} {p.Description}".Trim(),
                    Category = p.Category!.Name
                })
                .ToListAsync(cancellationToken);

            if (dbProducts.Count > 0)
            {
                // Weight tenant's own database products so the classifier prioritizes their custom categories
                trainingSamples.AddRange(dbProducts);
                trainingSamples.AddRange(dbProducts);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load live DB products during ML.NET training; proceeding with curated retail dataset.");
        }

        var dataView = _mlContext.Data.LoadFromEnumerable(trainingSamples);

        var pipeline = _mlContext.Transforms.Conversion.MapValueToKey(
                outputColumnName: "Label",
                inputColumnName: nameof(ProductCategoryInput.Category))
            .Append(_mlContext.Transforms.Text.FeaturizeText(
                outputColumnName: "Features",
                inputColumnName: nameof(ProductCategoryInput.ProductText)))
            .Append(_mlContext.MulticlassClassification.Trainers.SdcaMaximumEntropy(
                labelColumnName: "Label",
                featureColumnName: "Features",
                l2Regularization: 0.001f,
                l1Regularization: 0f,
                maximumNumberOfIterations: 120))
            .Append(_mlContext.Transforms.Conversion.MapKeyToValue(
                outputColumnName: "PredictedLabel",
                inputColumnName: "PredictedLabel"));

        var trainedModel = pipeline.Fit(dataView);
        var predictions = trainedModel.Transform(dataView);
        var metrics = _mlContext.MulticlassClassification.Evaluate(predictions, labelColumnName: "Label");

        var modelPath = GetModelPath();
        lock (ModelLock)
        {
            _mlContext.Model.Save(trainedModel, dataView.Schema, modelPath);
            _loadedModel = trainedModel;
            _loadedSchema = dataView.Schema;
            _labelNames = ExtractSlotNames(predictions.Schema);
            _lastTrainedAt = DateTimeOffset.UtcNow;
            _lastMicroAccuracy = Math.Round(metrics.MicroAccuracy, 4);
            _lastSampleCount = trainingSamples.Count;
        }

        _logger.LogInformation(
            "ML.NET Product Categorizer trained on {Count} samples. MicroAccuracy: {Micro:P2}, MacroAccuracy: {Macro:P2}. Saved to {Path}",
            trainingSamples.Count, metrics.MicroAccuracy, metrics.MacroAccuracy, modelPath);

        return new MlTrainingResultDto(
            ModelKey: "product-categorizer",
            ArtifactPath: modelPath,
            TrainingSamples: trainingSamples.Count,
            MicroAccuracy: Math.Round(metrics.MicroAccuracy, 4),
            MacroAccuracy: Math.Round(metrics.MacroAccuracy, 4),
            LogLoss: Math.Round(metrics.LogLoss, 4),
            TrainedAt: _lastTrainedAt.Value,
            Summary: $"Trained ML.NET SdcaMaximumEntropy classifier on {trainingSamples.Count} product samples ({metrics.MicroAccuracy:P1} accuracy)."
        );
    }

    public async Task<CategoryPredictionResultDto> PredictCategoryAsync(
        CategoryPredictionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        await EnsureModelLoadedAsync(cancellationToken);

        var combinedText = $"{request.ProductName} {request.Brand} {request.Description}".Trim();
        ProductCategoryPrediction prediction;
        string[] labels;

        lock (ModelLock)
        {
            using var engine = _mlContext.Model.CreatePredictionEngine<ProductCategoryInput, ProductCategoryPrediction>(_loadedModel!);
            prediction = engine.Predict(new ProductCategoryInput { ProductText = combinedText });
            labels = _labelNames;
        }

        var topCandidates = new List<CategoryPredictionScoreDto>();
        if (prediction.Scores != null && prediction.Scores.Length > 0)
        {
            for (var i = 0; i < prediction.Scores.Length; i++)
            {
                var label = i < labels.Length && !string.IsNullOrWhiteSpace(labels[i])
                    ? labels[i]
                    : (i == 0 ? prediction.PredictedCategory : $"Category-{i + 1}");
                topCandidates.Add(new CategoryPredictionScoreDto(label, (float)Math.Round(prediction.Scores[i], 4)));
            }

            topCandidates = topCandidates
                .OrderByDescending(c => c.Confidence)
                .Take(3)
                .ToList();
        }
        else
        {
            topCandidates.Add(new CategoryPredictionScoreDto(prediction.PredictedCategory, 0.92f));
        }

        var bestConfidence = topCandidates.FirstOrDefault()?.Confidence ?? 0.85f;
        Guid? matchedCategoryId = null;
        string predictedName = prediction.PredictedCategory;

        try
        {
            var tenantCategories = await _categoryRepository.GetQueryable()
                .Where(c => c.IsActive)
                .Select(c => new { c.Id, c.Name })
                .ToListAsync(cancellationToken);

            var exactOrPartial = tenantCategories.FirstOrDefault(c =>
                c.Name.Equals(predictedName, StringComparison.OrdinalIgnoreCase) ||
                predictedName.Contains(c.Name, StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains(predictedName.Split(' ')[0], StringComparison.OrdinalIgnoreCase));

            if (exactOrPartial != null)
            {
                matchedCategoryId = exactOrPartial.Id;
                predictedName = exactOrPartial.Name;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Skipping tenant category ID resolution.");
        }

        return new CategoryPredictionResultDto(
            ProductName: request.ProductName,
            PredictedCategory: predictedName,
            MatchedTenantCategoryId: matchedCategoryId,
            Confidence: bestConfidence,
            TopCandidates: topCandidates,
            EngineUsed: "ML.NET (product-categorizer.zip)"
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
                    _loadedModel = _mlContext.Model.Load(modelPath, out _loadedSchema);
                    // Run a dummy transform to extract slot names
                    var sampleDv = _mlContext.Data.LoadFromEnumerable(new[] { new ProductCategoryInput { ProductText = "Milk" } });
                    var transformed = _loadedModel.Transform(sampleDv);
                    _labelNames = ExtractSlotNames(transformed.Schema);
                    return;
                }
            }
        }

        await TrainModelAsync(cancellationToken);
    }

    private static string[] ExtractSlotNames(DataViewSchema schema)
    {
        var scoreCol = schema.GetColumnOrNull("Score");
        if (scoreCol.HasValue && scoreCol.Value.Annotations.Schema.GetColumnOrNull("SlotNames") != null)
        {
            VBuffer<ReadOnlyMemory<char>> slotNames = default;
            scoreCol.Value.GetSlotNames(ref slotNames);
            return slotNames.DenseValues().Select(v => v.ToString()).ToArray();
        }
        return [];
    }

    private static List<ProductCategoryInput> GetCuratedRetailDataset() =>
    [
        // Dairy & Beverages
        new() { ProductText = "Peak Full Cream Milk Powder 400g Tin Refill", Category = "Dairy & Beverages" },
        new() { ProductText = "Peak Evaporated Liquid Milk 160g", Category = "Dairy & Beverages" },
        new() { ProductText = "Dano Full Cream Milk Powder 800g", Category = "Dairy & Beverages" },
        new() { ProductText = "Three Crowns Evaporated Milk", Category = "Dairy & Beverages" },
        new() { ProductText = "Hollandia Yoghurt Strawberry Plain 1L", Category = "Dairy & Beverages" },
        new() { ProductText = "Hollandia Evap Milk 190g", Category = "Dairy & Beverages" },
        new() { ProductText = "Coca-Cola Original Zero Sugar 50cl Pet Bottle", Category = "Dairy & Beverages" },
        new() { ProductText = "Fanta Orange Sprite 50cl Pack Soft Drink", Category = "Dairy & Beverages" },
        new() { ProductText = "Pepsi Mirinda 7Up Soft Drink Bottle Can", Category = "Dairy & Beverages" },
        new() { ProductText = "Milo Chocolate Malt Drink Tin Refill 500g", Category = "Dairy & Beverages" },
        new() { ProductText = "Bournvita Cadbury Cocoa Drink 450g", Category = "Dairy & Beverages" },
        new() { ProductText = "Nescafe Classic Instant Coffee 3-in-1 Sachet", Category = "Dairy & Beverages" },
        new() { ProductText = "Lipton Yellow Label Green Tea Bags", Category = "Dairy & Beverages" },
        new() { ProductText = "Chivita 100% Fruit Juice Chi Exotic Pineapple Orange 1L", Category = "Dairy & Beverages" },
        new() { ProductText = "Eva Nestle Pure Life Bottled Table Water 75cl", Category = "Dairy & Beverages" },
        new() { ProductText = "Malta Guinness Amstel Malta Non-Alcoholic Malt Can", Category = "Dairy & Beverages" },
        new() { ProductText = "Monster Red Bull Energy Drink Can 250ml", Category = "Dairy & Beverages" },
        new() { ProductText = "Cheddar Mozzarella Cheese Butter Margarine Blue Band", Category = "Dairy & Beverages" },

        // Groceries & Staples
        new() { ProductText = "Golden Penny Semovita Semolina 2kg 5kg 10kg", Category = "Groceries & Staples" },
        new() { ProductText = "Mama Gold Royal Stallion Parboiled Long Grain Rice 50kg", Category = "Groceries & Staples" },
        new() { ProductText = "Basmati Thai Jasmine Rice 5kg Bag", Category = "Groceries & Staples" },
        new() { ProductText = "Indomie Instant Noodles Chicken Onion Super Pack Carton", Category = "Groceries & Staples" },
        new() { ProductText = "Golden Penny Spaghetti Macaroni Pasta 500g", Category = "Groceries & Staples" },
        new() { ProductText = "Dangote Honeywell Flour Granulated Sugar 1kg", Category = "Groceries & Staples" },
        new() { ProductText = "Devon King's Mamador Power Oil Vegetable Cooking Oil 3L 5L", Category = "Groceries & Staples" },
        new() { ProductText = "Knorr Maggi Star Seasoning Cubes Chicken Beef Pack", Category = "Groceries & Staples" },
        new() { ProductText = "Gino Sonia Tasty Tom Tomato Paste Tin Sachet", Category = "Groceries & Staples" },
        new() { ProductText = "Quaker Oats Kellogg's Cornflakes Golden Morn Cereal", Category = "Groceries & Staples" },
        new() { ProductText = "Titus Sardine Geisha Mackerel Canned Fish in Vegetable Oil", Category = "Groceries & Staples" },
        new() { ProductText = "Heinz Baked Beans Mayonnaise Ketchup Salad Cream", Category = "Groceries & Staples" },
        new() { ProductText = "Garri Ijebu Yellow White Poundo Yam Flour 2kg", Category = "Groceries & Staples" },
        new() { ProductText = "Honey Beans Oloyin Brown Beans Black Eye Peas", Category = "Groceries & Staples" },
        new() { ProductText = "Table Salt Thyme Curry Powder Black Pepper Garlic Spice", Category = "Groceries & Staples" },

        // Bakery & Pastries
        new() { ProductText = "Sliced Family Loaf Wheat Bread White Bread", Category = "Bakery & Pastries" },
        new() { ProductText = "Agege Sweet Sardine Coconut Bread Loaf", Category = "Bakery & Pastries" },
        new() { ProductText = "Butter Croissant Chocolate Danish Pastry Roll", Category = "Bakery & Pastries" },
        new() { ProductText = "Meat Pie Chicken Pie Sausage Roll Scotch Egg", Category = "Bakery & Pastries" },
        new() { ProductText = "Glazed Doughnut Jam Donut Blueberry Muffin Cupcake", Category = "Bakery & Pastries" },
        new() { ProductText = "Birthday Sponge Cake Red Velvet Chocolate Cake Slice", Category = "Bakery & Pastries" },
        new() { ProductText = "Burger Buns Hotdog Rolls Baguette Garlic Bread", Category = "Bakery & Pastries" },

        // Snacks & Confectionery
        new() { ProductText = "McVitie's Digestive Rich Tea Shortbread Biscuits", Category = "Snacks & Confectionery" },
        new() { ProductText = "Oreo Yale Coaster Cabin Crackers Wafer Biscuit", Category = "Snacks & Confectionery" },
        new() { ProductText = "Pringles Lays Potato Chips Plantain Chips Nachos", Category = "Snacks & Confectionery" },
        new() { ProductText = "Snickers Mars KitKat Cadbury Dairy Milk Chocolate Bar", Category = "Snacks & Confectionery" },
        new() { ProductText = "Gala Beef Roll Superbite Sausage Snack", Category = "Snacks & Confectionery" },
        new() { ProductText = "Roasted Cashew Nuts Peanuts Groundnut Popcorn Chin Chin", Category = "Snacks & Confectionery" },
        new() { ProductText = "Mentos Orbit Trident Chewing Gum Mint Candy", Category = "Snacks & Confectionery" },

        // Household & Cleaning
        new() { ProductText = "Ariel Omo Sunlight Washing Powder Laundry Detergent 1kg", Category = "Household & Cleaning" },
        new() { ProductText = "Morning Fresh Mama Lemon Dishwashing Liquid Soap", Category = "Household & Cleaning" },
        new() { ProductText = "Harpic Toilet Cleaner Jik Hypo Bleach Disinfectant", Category = "Household & Cleaning" },
        new() { ProductText = "Dettol Savlon Antiseptic Liquid Disinfectant 500ml", Category = "Household & Cleaning" },
        new() { ProductText = "Rose Carla Toilet Tissue Roll Kitchen Paper Towel Serviette", Category = "Household & Cleaning" },
        new() { ProductText = "Raid Baygon Mortein Insecticide Mosquito Spray", Category = "Household & Cleaning" },
        new() { ProductText = "Air Wick Glade Air Freshener Spray Mop Broom Trash Bags", Category = "Household & Cleaning" },

        // Personal Care & Beauty
        new() { ProductText = "CloseUp Oral-B Sensodyne Pepsodent Toothpaste Toothbrush", Category = "Personal Care & Beauty" },
        new() { ProductText = "Lux Dettol Premier Safeguard Dove Bathing Bar Soap Body Wash", Category = "Personal Care & Beauty" },
        new() { ProductText = "Nivea Vaseline Body Lotion Cream Cocoa Butter 400ml", Category = "Personal Care & Beauty" },
        new() { ProductText = "Rexona Sure Nivea Roll-On Deodorant Body Spray Perfume", Category = "Personal Care & Beauty" },
        new() { ProductText = "Always Lady Care Sanitary Pads Pampers Huggies Baby Diapers Wipes", Category = "Personal Care & Beauty" },
        new() { ProductText = "Head & Shoulders Pantene Hair Shampoo Conditioner Hair Relaxer", Category = "Personal Care & Beauty" },
        new() { ProductText = "Gillette Shaving Stick Razor Aftershave Gel", Category = "Personal Care & Beauty" },

        // Pharmacy & Health
        new() { ProductText = "Panadol Emzor Paracetamol 500mg Pain Relief Tablets", Category = "Pharmacy & Health" },
        new() { ProductText = "Ibuprofen Aspirin Diclofenac Analgesic Capsules", Category = "Pharmacy & Health" },
        new() { ProductText = "Vitamin C 1000mg Multivitamin Cod Liver Oil Supplement", Category = "Pharmacy & Health" },
        new() { ProductText = "Coartem Lonart Amatem Antimalarial Tablet Syrup", Category = "Pharmacy & Health" },
        new() { ProductText = "Benylin Tutolin Cough Syrup Strepsils Throat Lozenges", Category = "Pharmacy & Health" },
        new() { ProductText = "First Aid Bandage Methylated Spirit Hydrogen Peroxide Plasters", Category = "Pharmacy & Health" },
        new() { ProductText = "Blood Pressure Monitor Glucometer Test Strips Thermometer", Category = "Pharmacy & Health" },

        // Electronics & Accessories
        new() { ProductText = "USB-C Lightning Fast Charger Cable 20W Power Adapter", Category = "Electronics & Accessories" },
        new() { ProductText = "Oraimo Anker 20000mAh Power Bank Portable Charger", Category = "Electronics & Accessories" },
        new() { ProductText = "Bluetooth Wireless Earbuds Headphones Speaker", Category = "Electronics & Accessories" },
        new() { ProductText = "Extension Socket Surge Protector LED Bulb Rechargeable Lamp", Category = "Electronics & Accessories" },
        new() { ProductText = "AA AAA Duracell Alkaline Batteries Flash Drive SD Card", Category = "Electronics & Accessories" },
        new() { ProductText = "Thermal Receipt Printer Paper Roll 80mm Barcode Scanner", Category = "Electronics & Accessories" }
    ];
}
