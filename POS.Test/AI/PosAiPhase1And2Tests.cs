using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using POS.AI.Configuration;
using POS.AI.MachineLearning.AnomalyDetection;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.Models;
using POS.AI.Providers;
using POS.Domain.Entities;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.AI;

public class PosAiPhase1And2Tests
{
    private static IOptions<AiSettings> CreateTestSettings()
    {
        var trainedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "POS.AI", "TrainedModels"));
        return Options.Create(new AiSettings
        {
            Provider = "Gemini",
            ModelsDirectory = trainedDir
        });
    }

    [Fact]
    public async Task Phase2_ProductCategorizer_Trains_SavesZip_And_PredictsAccurately()
    {
        // Arrange
        var productRepo = Substitute.For<IProductRepository>();
        var categoryRepo = Substitute.For<ICategoryRepository>();
        productRepo.GetQueryable().Returns(Enumerable.Empty<Product>().AsQueryable());
        categoryRepo.GetQueryable().Returns(Enumerable.Empty<Category>().AsQueryable());

        var settings = CreateTestSettings();
        var service = new ProductCategorizerService(
            productRepo,
            categoryRepo,
            settings,
            NullLogger<ProductCategorizerService>.Instance);

        // Act 1: Train the ML.NET Model
        var trainResult = await service.TrainModelAsync();

        // Assert 1: Model artifact saved & high accuracy achieved
        trainResult.Should().NotBeNull();
        trainResult.TrainingSamples.Should().BeGreaterThanOrEqualTo(60);
        trainResult.MicroAccuracy.Should().BeGreaterThan(0.80);
        File.Exists(trainResult.ArtifactPath).Should().BeTrue("product-categorizer.zip should be persisted to disk");

        // Act 2: Predict categories on unseen product names
        var milkPred = await service.PredictCategoryAsync(new CategoryPredictionRequestDto("Peak Full Cream Milk Powder 400g"));
        var pharmaPred = await service.PredictCategoryAsync(new CategoryPredictionRequestDto("Panadol Paracetamol 500mg Pain Relief Tablets"));
        var techPred = await service.PredictCategoryAsync(new CategoryPredictionRequestDto("Oraimo 20000mAh Fast Charging Power Bank USB-C"));

        // Assert 2
        milkPred.PredictedCategory.Should().Be("Dairy & Beverages");
        milkPred.Confidence.Should().BeGreaterThan(0.50f);

        pharmaPred.PredictedCategory.Should().Be("Pharmacy & Health");
        techPred.PredictedCategory.Should().Be("Electronics & Accessories");
    }

    [Fact]
    public async Task Phase2_InventoryForecaster_Trains_And_SavesZipArtifact()
    {
        // Arrange
        var inventoryRepo = Substitute.For<IInventoryRepository>();
        var transactionRepo = Substitute.For<ITransactionRepository>();
        inventoryRepo.GetQueryable().Returns(Enumerable.Empty<Inventory>().AsQueryable());
        transactionRepo.GetQueryable().Returns(Enumerable.Empty<Transaction>().AsQueryable());

        var settings = CreateTestSettings();
        var service = new InventoryForecasterService(
            inventoryRepo,
            transactionRepo,
            settings,
            NullLogger<InventoryForecasterService>.Instance);

        // Act
        var trainResult = await service.TrainModelAsync();

        // Assert
        trainResult.Should().NotBeNull();
        trainResult.TrainingSamples.Should().BeGreaterThanOrEqualTo(100);
        File.Exists(trainResult.ArtifactPath).Should().BeTrue("demand-forecaster.zip should be persisted to disk");
        service.GetStatus().IsTrained.Should().BeTrue();
    }

    [Fact]
    public void Phase2_PriceAnomalyService_Detects_PriceTypoSpike_And_Allows_NormalChange()
    {
        // Arrange
        var anomalyService = new PriceAnomalyService();

        // Act 1: Accidental 10x price typo (5,000 -> 50,000)
        var spikeResult = anomalyService.CheckPriceAnomaly(new PriceAnomalyCheckRequestDto(
            ProductId: Guid.NewGuid(),
            ProductName: "Golden Penny Semovita 5kg",
            CurrentOrHistoricalPrice: 5000m,
            ProposedPrice: 50000m));

        // Act 2: Normal 5% price adjustment (5,000 -> 5,250)
        var normalResult = anomalyService.CheckPriceAnomaly(new PriceAnomalyCheckRequestDto(
            ProductId: Guid.NewGuid(),
            ProductName: "Golden Penny Semovita 5kg",
            CurrentOrHistoricalPrice: 5000m,
            ProposedPrice: 5250m));

        // Assert
        spikeResult.IsAnomaly.Should().BeTrue();
        spikeResult.ChangePercentage.Should().Be(900m);
        spikeResult.Severity.Should().Contain("Critical");

        normalResult.IsAnomaly.Should().BeFalse();
        normalResult.ChangePercentage.Should().Be(5m);
    }

    [Fact]
    public void Phase1_MultiProviderChatClient_ExposesAllFiveProviders_And_ZeroLocalRamDefault()
    {
        // Arrange
        var httpFactory = Substitute.For<IHttpClientFactory>();
        var categorizer = Substitute.For<IProductCategorizerService>();
        var forecaster = Substitute.For<IInventoryForecasterService>();
        var settings = CreateTestSettings();

        var client = new MultiProviderChatClient(
            httpFactory,
            settings,
            categorizer,
            forecaster,
            NullLogger<MultiProviderChatClient>.Instance);

        // Act
        var status = client.GetSystemStatus();

        // Assert
        status.ActiveProvider.Should().Be("Gemini");
        status.ZeroLocalRamMode.Should().BeTrue();
        status.AvailableProviders.Select(p => p.Name).Should().Contain(["Gemini", "Groq", "GitHubModels", "OpenAI", "Ollama"]);
    }
}
