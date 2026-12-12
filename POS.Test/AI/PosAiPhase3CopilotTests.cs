using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using POS.AI.Agents;
using POS.AI.Agents.Tools;
using POS.AI.Configuration;
using POS.AI.MachineLearning.AnomalyDetection;
using POS.AI.MachineLearning.Categorization;
using POS.AI.MachineLearning.Forecasting;
using POS.AI.MachineLearning.Intent;
using POS.AI.Models;
using POS.AI.Providers;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.AI;

public class PosAiPhase3CopilotTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
        private int _callCount;

        public List<Uri?> RequestedUris { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUris.Add(request.RequestUri);
            var idx = Interlocked.Increment(ref _callCount);
            return Task.FromResult(_responder(request, idx));
        }
    }

    private static PosCopilotOrchestrator BuildOrchestrator(
        out IGiftCardAiTools giftCardTools,
        out IOnboardingAiTools onboardingTools,
        IEnumerable<Tenant>? seededTenants = null,
        IEnumerable<GiftCard>? seededGiftCards = null,
        IEnumerable<Store>? seededStores = null,
        bool isSuperAdmin = false,
        AiSettings? customSettings = null,
        HttpMessageHandler? httpHandler = null,
        MultiProviderChatClient? existingChatClient = null)
    {
        var trainedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "POS.AI", "TrainedModels"));
        var aiSettings = customSettings ?? new AiSettings
        {
            Provider = "Gemini",
            ModelsDirectory = trainedDir
        };
        if (string.IsNullOrWhiteSpace(aiSettings.ModelsDirectory) || aiSettings.ModelsDirectory == "TrainedModels")
        {
            aiSettings.ModelsDirectory = trainedDir;
        }
        var settings = Options.Create(aiSettings);

        var tenantRepo = Substitute.For<ITenantRepository>();
        var productRepo = Substitute.For<IProductRepository>();
        var categoryRepo = Substitute.For<ICategoryRepository>();
        var variantRepo = Substitute.For<IProductVariantRepository>();
        var inventoryRepo = Substitute.For<IInventoryRepository>();
        var transactionRepo = Substitute.For<ITransactionRepository>();
        var giftCardRepo = Substitute.For<IGiftCardRepository>();
        var storeRepo = Substitute.For<IStoreRepository>();
        var customerRepo = Substitute.For<ICustomerRepository>();
        var staffRepo = Substitute.For<IStaffRepository>();
        var tenantContext = Substitute.For<ITenantContext>();
        var uow = Substitute.For<IUnitOfWork>();

        tenantContext.IsSuperAdmin.Returns(isSuperAdmin);
        if (!isSuperAdmin)
        {
            var firstTenantId = seededTenants?.FirstOrDefault()?.Id ?? Guid.NewGuid();
            tenantContext.TenantId.Returns(firstTenantId);
        }
        tenantRepo.GetQueryable().Returns((seededTenants ?? Enumerable.Empty<Tenant>()).AsQueryable());
        productRepo.GetQueryable().Returns(Enumerable.Empty<Product>().AsQueryable());
        categoryRepo.GetQueryable().Returns(Enumerable.Empty<Category>().AsQueryable());
        variantRepo.GetQueryable().Returns(Enumerable.Empty<ProductVariant>().AsQueryable());
        inventoryRepo.GetQueryable().Returns(Enumerable.Empty<Inventory>().AsQueryable());
        transactionRepo.GetQueryable().Returns(Enumerable.Empty<Transaction>().AsQueryable());
        giftCardRepo.GetQueryable().Returns((seededGiftCards ?? Enumerable.Empty<GiftCard>()).AsQueryable());
        storeRepo.GetQueryable().Returns((seededStores ?? Enumerable.Empty<Store>()).AsQueryable());
        customerRepo.GetQueryable().Returns(Enumerable.Empty<Customer>().AsQueryable());
        staffRepo.GetQueryable().Returns(Enumerable.Empty<Staff>().AsQueryable());

        var categorizer = new ProductCategorizerService(productRepo, categoryRepo, settings, NullLogger<ProductCategorizerService>.Instance);
        var forecaster = new InventoryForecasterService(inventoryRepo, transactionRepo, settings, NullLogger<InventoryForecasterService>.Instance);
        var anomaly = new PriceAnomalyService();
        var intentClassifier = new IntentClassifierService(settings, NullLogger<IntentClassifierService>.Instance);

        var gc = new GiftCardAiTools(giftCardRepo, storeRepo, tenantContext, uow);
        var ob = new OnboardingAiTools(categorizer);
        var catInv = new CatalogInventoryAiTools(
            variantRepo,
            productRepo,
            categoryRepo,
            inventoryRepo,
            storeRepo,
            tenantRepo,
            categorizer,
            forecaster,
            anomaly,
            tenantContext,
            uow);
        var analytics = new AnalyticsAndOperationsAiTools(storeRepo, transactionRepo, inventoryRepo);
        var directory = new TenantAndDirectoryAiTools(tenantRepo, storeRepo, productRepo, categoryRepo, customerRepo, staffRepo, giftCardRepo, tenantContext);

        giftCardTools = gc;
        onboardingTools = ob;

        var modules = new IPosAiToolModule[] { gc, ob, catInv, analytics, directory };
        var httpFactory = Substitute.For<IHttpClientFactory>();
        if (httpHandler != null)
        {
            httpFactory.CreateClient("PosAiLlmClient").Returns(_ => new HttpClient(httpHandler, disposeHandler: false));
        }

        var chatClient = existingChatClient ?? new MultiProviderChatClient(
            httpFactory,
            settings,
            categorizer,
            forecaster,
            NullLogger<MultiProviderChatClient>.Instance,
            intentClassifier);

        return new PosCopilotOrchestrator(
            modules,
            gc,
            ob,
            catInv,
            analytics,
            directory,
            tenantContext,
            chatClient,
            chatClient,
            intentClassifier);
    }

    [Fact]
    public async Task Phase3_CompoundPrompt_1000Cards_Inventory_And_StoreComparison_ChainsAllThreeTools()
    {
        // Arrange
        var orchestrator = BuildOrchestrator(out _, out _);
        var prompt = "Create 1,000 gift cards for my store at ₦5,000 each ready to print, track inventories, and check transactions to tell me which store does better.";

        // Act
        var response = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto(prompt));

        // Assert
        response.ExecutedTools.Should().HaveCount(3);
        response.ExecutedTools.Should().Contain(t => t.Contains("DraftBatchGiftCards"));
        response.ExecutedTools.Should().Contain(t => t.Contains("ForecastStockoutsAndDraftRequisition"));
        response.ExecutedTools.Should().Contain(t => t.Contains("CompareStorePerformance"));

        response.ActionCards.Should().HaveCount(3);
        response.ActionCards.Select(c => c.CardType).Should().Contain(
            ["GiftCardBatchPrint", "StockRequisitionDraft", "StorePerformanceComparison"]);
    }

    [Fact]
    public async Task Phase3_CompoundPrompt_EmptyBalance_And_BlockCard_ChainsBothGiftCardTools()
    {
        // Arrange
        var orchestrator = BuildOrchestrator(out _, out _);
        var prompt = "Check for empty card balance and block compromised card #GC-8842 immediately.";

        // Act
        var response = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto(prompt));

        // Assert
        response.ExecutedTools.Should().Contain(t => t.Contains("ScanEmptyGiftCards"));
        response.ExecutedTools.Should().Contain(t => t.Contains("BlockOrReplaceGiftCard"));
        response.ActionCards.Select(c => c.CardType).Should().Contain(["EmptyGiftCardsAudit", "GiftCardSecurityAction"]);
    }

    [Fact]
    public async Task Phase3_ExecuteBatchIssue_Generates_1000_PrintableGiftCards_WithBarcodesAndQr()
    {
        // Arrange
        _ = BuildOrchestrator(out var giftCardTools, out _);

        // Act
        var batchResult = await giftCardTools.ExecuteBatchIssueGiftCardsAsync(new BatchIssueGiftCardsRequestDto(
            Quantity: 1000,
            InitialValue: 5000m,
            Prefix: "GC-WUS",
            PrintFormat: "Both"));

        // Assert
        batchResult.QuantityCreated.Should().Be(1000);
        batchResult.TotalBatchValue.Should().Be(5_000_000m);
        batchResult.PrintableCards.Should().HaveCount(1000);
        batchResult.PrintableCards.First().CardNumber.Should().StartWith("GCWUS-");
        batchResult.PrintableCards.First().QrPayload.Should().Contain("RETAILOS:GC:");
    }

    [Fact]
    public async Task Phase3_OnboardingExtractor_ExtractsBranches_And_ClassifiesProductsWithMlNet()
    {
        // Arrange
        _ = BuildOrchestrator(out _, out var onboardingTools);

        // Act
        var draft = await onboardingTools.ExtractOnboardingDraftAsync(new OnboardingExtractRequestDto(
            BusinessDescription: "We are opening a 2-branch store called FreshMart Retail in Abuja (Wuse and Garki) with 6 cashiers.",
            RawProductListText: "Peak Full Cream Milk 400g, 3800, 80\nPanadol Extra Paracetamol 500mg, 1200, 150"));

        // Assert
        draft.BusinessName.Should().Be("FreshMart Retail");
        draft.Stores.Should().HaveCount(2);
        draft.SuggestedStaffCount.Should().Be(6);
        draft.Products.Should().HaveCount(2);
        draft.Products[0].PredictedCategory.Should().Be("Dairy & Beverages");
        draft.Products[1].PredictedCategory.Should().Be("Pharmacy & Health");
    }

    [Fact]
    public async Task RetailAgent_RegisteredTenantsQuery_ReadsLiveDatabase_AndDoesNotTriggerOnboarding()
    {
        // Arrange
        var tenants = new[]
        {
            new Tenant { Id = Guid.NewGuid(), BusinessName = "Chidan smart store", Slug = "Chi_smt_str", ContactEmail = "chidan@gmail.com", Country = "Nigeria", IsActive = true },
            new Tenant { Id = Guid.NewGuid(), BusinessName = "Airealtage Smart Store", Slug = "AIR-SMT-STR", ContactEmail = "Airealtage2011@gmail.com", Country = "Nigeria", IsActive = true },
            new Tenant { Id = Guid.NewGuid(), BusinessName = "RetailOS System", Slug = "system", ContactEmail = "admin@retailos.com", Country = "Nigeria", IsActive = true }
        };
        var orchestrator = BuildOrchestrator(out _, out _, tenants, isSuperAdmin: true);

        // Act
        var response = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("can I see the list of company or tenant registered on this app"));

        // Assert
        response.ExecutedTools.Should().Contain("TenantAndDirectoryAiTools.ListRegisteredTenants");
        response.ExecutedTools.Should().NotContain(t => t.Contains("Onboarding"));
        response.Reply.Should().Contain("Chidan smart store");
        response.Reply.Should().Contain("Airealtage Smart Store");
        response.Reply.Should().Contain("RetailOS System");
        response.ActionCards.Should().ContainSingle(c => c.CardType == "TenantDirectory");
    }

    [Fact]
    public async Task RetailAgent_ExplicitOnboardingPrompt_RoutesToOnboardingTool()
    {
        // Arrange
        var orchestrator = BuildOrchestrator(out _, out _);

        // Act
        var response = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("Onboard a new company called MegaMart in Lagos with 2 branches"));

        // Assert
        response.ExecutedTools.Should().Contain(t => t.Contains("OnboardingAiTools.ExtractCompanyOnboardingDraft"));
        response.ExecutedTools.Should().NotContain("TenantAndDirectoryAiTools.ListRegisteredTenants");
        response.ActionCards.Should().ContainSingle(c => c.CardType == "OnboardingDraft");
        response.Reply.Should().Contain("MegaMart");
    }

    [Fact]
    public async Task RetailAgent_GreetingHello_RepliesNaturallyWithoutUnrelatedAnalyticsCards()
    {
        // Arrange
        var orchestrator = BuildOrchestrator(out _, out _);

        // Act
        var response = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Hello"));

        // Assert
        response.ExecutedTools.Should().BeEmpty();
        response.ActionCards.Should().BeEmpty();
        response.Reply.Should().NotContain("top-performing store");
        response.Reply.Should().NotContain("Live RetailOS Database Summary");
        response.Reply.Should().Contain("Hello");
    }

    [Fact]
    public async Task RetailAgent_CheckGiftCardBalances_ListsEachCardAndBalance()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-AIR-0001", InitialValue = 50000m, Balance = 32500m, IsActive = true },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-AIR-0002", InitialValue = 10000m, Balance = 10000m, IsActive = true }
        };
        var orchestrator = BuildOrchestrator(out _, out _, seededGiftCards: cards);

        // Act
        var response = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("can you check the balance of each gift card for me"));

        // Assert
        response.ExecutedTools.Should().Contain("GiftCardAiTools.ListGiftCardsAndBalances");
        response.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardBalanceList");
        response.Reply.Should().Contain("GC-AIR-0001");
        response.Reply.Should().Contain("32,500.00");
        response.Reply.Should().Contain("GC-AIR-0002");
        response.Reply.Should().Contain("42,500.00");
    }

    [Theory]
    [InlineData("can you setup 2 card for anonymous users and put 50,000 naira balce to each")]
    [InlineData("create 2 cards with 50k each")]
    public async Task RetailAgent_GiftCard50kAndNairaParsing_SetsCorrect50000ValueFor2Cards(string prompt)
    {
        // Arrange
        var orchestrator = BuildOrchestrator(out _, out _);

        // Act
        var response = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto(prompt));

        // Assert
        response.ExecutedTools.Should().Contain("GiftCardAiTools.DraftBatchGiftCards");
        var card = response.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardBatchPrint").Subject;
        var batch = card.Payload.Should().BeOfType<BatchIssueGiftCardsResultDto>().Subject;
        batch.QuantityRequested.Should().Be(2);
        batch.InitialValuePerCard.Should().Be(50000m);
        batch.TotalBatchValue.Should().Be(100000m);
    }

    [Fact]
    public async Task RetailAgent_CreateProductSlotFilling_AsksMissingFieldsThenCreatesOnFollowUp()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var tenants = new[]
        {
            new Tenant { Id = tenantId, BusinessName = "Airealtage Smart Store", Slug = "air-smt-str", ContactEmail = "air@test.com", Country = "Nigeria", IsActive = true }
        };
        var stores = new[]
        {
            new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG-01", Name = "lagos airealtage mall", Address = "Plot 1", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true }
        };
        var orchestrator = BuildOrchestrator(out _, out _, seededTenants: tenants, seededStores: stores);

        // Act 1: User asks to create a new product without details
        var turn1 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("create a new product"));

        // Assert 1: Checks requirements and asks user for Name & Selling Price
        turn1.ExecutedTools.Should().Contain("CatalogInventoryAiTools.InteractiveCreateProduct");
        var wizard1 = turn1.ActionCards.Should().ContainSingle(c => c.CardType == "ProductCreationWizard").Subject;
        var prodRes1 = wizard1.Payload.Should().BeOfType<AiCreateProductResultDto>().Subject;
        prodRes1.IsComplete.Should().BeFalse();
        prodRes1.WasCreated.Should().BeFalse();
        prodRes1.MissingFields.Should().Contain(["Product Name", "Selling Price (₦)"]);
        turn1.Reply.Should().Contain("Product Name");
        turn1.Reply.Should().Contain("Selling Price");

        // Act 2: User replies with the requested details
        var history = new List<CopilotHistoryMessageDto>
        {
            new("user", "create a new product"),
            new("assistant", turn1.Reply)
        };
        var turn2 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto(
            Prompt: "Peak Milk 400g, selling price 4500, cost 3500, stock 100",
            History: history));

        // Assert 2: Creates the product, predicts category via ML.NET, and seeds 100 units in store inventory
        turn2.ExecutedTools.Should().Contain("CatalogInventoryAiTools.InteractiveCreateProduct");
        var wizard2 = turn2.ActionCards.Should().ContainSingle(c => c.CardType == "ProductCreationWizard").Subject;
        var prodRes2 = wizard2.Payload.Should().BeOfType<AiCreateProductResultDto>().Subject;
        prodRes2.IsComplete.Should().BeTrue();
        prodRes2.WasCreated.Should().BeTrue();
        prodRes2.Name.Should().Be("Peak Milk 400g");
        prodRes2.SellingPrice.Should().Be(4500m);
        prodRes2.CostPrice.Should().Be(3500m);
        prodRes2.InitialStockQuantity.Should().Be(100);
        prodRes2.PredictedCategory.Should().Be("Dairy & Beverages");
        prodRes2.StoreName.Should().Be("lagos airealtage mall");
    }

    [Fact]
    public async Task RetailAgent_SingularGiftcardWith10kBalance_DraftsExactly1CardNot100()
    {
        // Arrange (TenantAdmin / Store Staff)
        var orchestrator = BuildOrchestrator(out _, out _, isSuperAdmin: false);

        // Act
        var response = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("create a giftcard for anonymous user and put 10k balance"));

        // Assert
        response.ExecutedTools.Should().Contain("GiftCardAiTools.DraftBatchGiftCards");
        var card = response.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardBatchPrint").Subject;
        var batch = card.Payload.Should().BeOfType<BatchIssueGiftCardsResultDto>().Subject;
        batch.QuantityRequested.Should().Be(1);
        batch.InitialValuePerCard.Should().Be(10000m);
        batch.TotalBatchValue.Should().Be(10000m);
    }

    [Fact]
    public async Task RetailAgent_SuperAdminCannotCreateGiftCardsOrProducts_ReturnsReadOnlyPolicyMessage()
    {
        // Arrange (System SuperAdmin)
        var orchestrator = BuildOrchestrator(out _, out _, isSuperAdmin: true);

        // Act 1: SuperAdmin tries to create a gift card
        var gcResp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("create a giftcard for anonymous user and put 10k balance"));

        // Act 2: SuperAdmin tries to create a product
        var prodResp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("create a new product"));

        // Assert
        gcResp.ExecutedTools.Should().Contain("PolicyGuard.SuperAdminReadOnly");
        gcResp.ExecutedTools.Should().NotContain(t => t.Contains("DraftBatchGiftCards"));
        gcResp.ActionCards.Should().BeEmpty();
        gcResp.Reply.Should().Contain("read-only oversight");

        prodResp.ExecutedTools.Should().Contain("PolicyGuard.SuperAdminReadOnly");
        prodResp.ExecutedTools.Should().NotContain(t => t.Contains("InteractiveCreateProduct"));
        prodResp.ActionCards.Should().BeEmpty();
        prodResp.Reply.Should().Contain("read-only oversight");
    }

    [Theory]
    [InlineData("Can you tell me how many giftcard do we have, and also the active and inactive giftcard")]
    [InlineData("Can you tell me how many card do we have, and also the active and inactive card")]
    public async Task RetailAgent_HowManyGiftCardsActiveAndInactive_ReturnsExactCounts(string prompt)
    {
        // Arrange (SuperAdmin CAN read gift cards and counts)
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-001", InitialValue = 10000m, Balance = 10000m, IsActive = true },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-002", InitialValue = 5000m, Balance = 2500m, IsActive = true },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-003", InitialValue = 5000m, Balance = 0m, IsActive = false }
        };
        var orchestrator = BuildOrchestrator(out _, out _, seededGiftCards: cards, isSuperAdmin: true);

        // Act
        var response = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto(prompt));

        // Assert
        response.ExecutedTools.Should().Contain("GiftCardAiTools.ListGiftCardsAndBalances");
        var card = response.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardBalanceList").Subject;
        var report = card.Payload.Should().BeOfType<GiftCardBalanceListDto>().Subject;
        report.TotalCards.Should().Be(3);
        report.ActiveCards.Should().Be(2);
        report.InactiveCards.Should().Be(1);
        response.Reply.Should().Contain("3 gift card(s)");
        response.Reply.Should().Contain("2 active");
        response.Reply.Should().Contain("1 inactive");
    }

    [Fact]
    public async Task RetailAgent_DeleteGiftCardsByPrefix_DraftsExactMatches_AndDeletesOnConfirm()
    {
        // Arrange (TenantAdmin with mixed original + AI test cards)
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-MAI-620001", InitialValue = 5000m, Balance = 5000m, IsActive = true, Notes = "AI Batch Issuance (BATCH-1)" },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-MAI-620002", InitialValue = 5000m, Balance = 5000m, IsActive = true, Notes = "AI Batch Issuance (BATCH-1)" },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "RLTG126635734677", InitialValue = 20000m, Balance = 20000m, IsActive = true }
        };
        var orchestrator = BuildOrchestrator(out var gcTools, out _, seededGiftCards: cards, isSuperAdmin: false);

        // Act 1: User asks to delete cards starting with GC-MAI
        var resp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("delete the whole card that start with GC-MAI"));

        // Assert 1: Draft preview matches ONLY the 2 GC-MAI cards (leaves RLTG card untouched!)
        resp.ExecutedTools.Should().Contain("GiftCardAiTools.DeleteGiftCardsByFilter");
        resp.ExecutedTools.Should().NotContain(t => t.Contains("DraftBatchGiftCards"));
        resp.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardDeleteDraft");
        resp.Reply.Should().Contain("2 gift card(s)");
        resp.Reply.Should().Contain("GC-MAI-620001");
        resp.Reply.Should().NotContain("RLTG126635734677");

        // Act 2: Confirm deletion
        var deleted = await gcTools.DeleteGiftCardsByFilterAsync(
            new DeleteGiftCardsRequestDto("GC-MAI", OnlyAiGenerated: false, CommitNow: true));

        // Assert 2
        deleted.Executed.Should().BeTrue();
        deleted.DeletedCount.Should().Be(2);
    }

    [Fact]
    public async Task RetailAgent_DeleteAllAiCreatedCards_MatchesOnlyAiGeneratedBatch()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-LAG-320001", InitialValue = 10000m, Balance = 10000m, IsActive = true, Notes = "AI Batch Issuance (BATCH-2)" },
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "RLTG292625355935", InitialValue = 15000m, Balance = 15000m, IsActive = true, Notes = "Manual card" }
        };
        var orchestrator = BuildOrchestrator(out _, out _, seededGiftCards: cards, isSuperAdmin: false);

        // Act
        var resp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("delete all the cards you created"));

        // Assert
        resp.ExecutedTools.Should().Contain("GiftCardAiTools.DeleteGiftCardsByFilter");
        resp.ExecutedTools.Should().NotContain(t => t.Contains("DraftBatchGiftCards"));
        resp.Reply.Should().Contain("1 gift card(s)");
        resp.Reply.Should().Contain("GC-LAG-320001");
        resp.Reply.Should().NotContain("RLTG292625355935");
    }

    [Fact]
    public async Task RetailAgent_OfflineMode_FreezeUnfreezeAndTopUpGiftCard_WorkAccurately()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-MAI-620001", InitialValue = 5000m, Balance = 5000m, IsActive = true }
        };
        var orchestrator = BuildOrchestrator(out _, out _, seededGiftCards: cards, isSuperAdmin: false);

        // Act 1: Exact user prompt from screenshot ("GC-MAI-620001 freeze the card with this number")
        var freezeResp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("GC-MAI-620001 freeze the card with this number"));

        // Act 2: Unfreeze / reactivate card
        var unfreezeResp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("unfreeze GC-MAI-620001"));

        // Act 3: Top up card with 10k (ensuring 620001 in card number is NOT mistaken for amount!)
        var topUpResp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("top up GC-MAI-620001 with 10k"));

        // Assert 1: Freeze
        freezeResp.ExecutedTools.Should().Contain("GiftCardAiTools.BlockOrReplaceGiftCard");
        var freezeCard = freezeResp.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardSecurityAction").Subject;
        var freezePayload = freezeCard.Payload.Should().BeOfType<GiftCardSecurityActionRequestDto>().Subject;
        freezePayload.CardNumberOrQuery.Should().Be("GC-MAI-620001");
        freezePayload.ActionType.Should().Be("Block");

        // Assert 2: Unfreeze
        unfreezeResp.ExecutedTools.Should().Contain("GiftCardAiTools.BlockOrReplaceGiftCard");
        var unfreezeCard = unfreezeResp.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardSecurityAction").Subject;
        var unfreezePayload = unfreezeCard.Payload.Should().BeOfType<GiftCardSecurityActionRequestDto>().Subject;
        unfreezePayload.CardNumberOrQuery.Should().Be("GC-MAI-620001");
        unfreezePayload.ActionType.Should().Be("Activate");

        // Assert 3: Top-Up
        topUpResp.ExecutedTools.Should().Contain("GiftCardAiTools.RechargeGiftCard");
        topUpResp.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardRechargeDraft");
        topUpResp.Reply.Should().Contain("10,000.00");
        topUpResp.Reply.Should().Contain("15,000.00");
    }

    [Fact]
    public async Task RetailAgent_NativeLlmToolCallingLoop_ExecutesFreezeToolAndReturnsNaturalReply()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var cards = new[]
        {
            new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-MAI-620001", InitialValue = 5000m, Balance = 5000m, IsActive = true }
        };

        var handler = new StubHttpMessageHandler((req, callIdx) =>
        {
            if (callIdx == 1)
            {
                // Round 1: Gemini returns native tool_call for BlockOrReplaceGiftCard
                const string toolCallJson = """
                {
                  "choices": [{
                    "message": {
                      "role": "assistant",
                      "content": null,
                      "tool_calls": [{
                        "id": "call_freeze_1",
                        "type": "function",
                        "function": {
                          "name": "BlockOrReplaceGiftCard",
                          "arguments": "{\"cardNumber\":\"GC-MAI-620001\",\"actionType\":\"Block\"}"
                        }
                      }]
                    }
                  }]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(toolCallJson, Encoding.UTF8, "application/json")
                };
            }

            // Round 2: Gemini synthesizes final natural response after receiving C# tool output
            const string finalJson = """
            {
              "choices": [{
                "message": {
                  "role": "assistant",
                  "content": "I found gift card GC-MAI-620001 (Balance: ₦5,000.00) and prepared the freeze action. Click Confirm Block below to freeze it immediately."
                }
              }]
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(finalJson, Encoding.UTF8, "application/json")
            };
        });

        var settings = new AiSettings
        {
            Provider = "Gemini",
            Gemini = new ProviderEndpointConfig
            {
                Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                ModelId = "gemini-2.5-flash",
                ApiKey = "test-gemini-key"
            }
        };

        var orchestrator = BuildOrchestrator(out _, out _, seededGiftCards: cards, isSuperAdmin: false, customSettings: settings, httpHandler: handler);

        // Act
        var resp = await orchestrator.ProcessPromptAsync(
            new CopilotChatRequestDto("GC-MAI-620001 freeze the card with this number"));

        // Assert
        handler.RequestedUris.Should().HaveCount(2);
        resp.ProviderUsed.Should().Contain("Gemini").And.Contain("Live");
        resp.ExecutedTools.Should().Contain("GiftCardAiTools.BlockOrReplaceGiftCard");
        resp.ActionCards.Should().ContainSingle(c => c.CardType == "GiftCardSecurityAction");
        resp.Reply.Should().Contain("GC-MAI-620001");
    }

    [Fact]
    public async Task RetailAgent_AutomaticFailover_GeminiHttp429_SwitchesInstantlyToGroqOnSameRequest()
    {
        // Arrange: Both Gemini (primary) and Groq (backup) configured; Gemini hits HTTP 429 quota limit
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.Host.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"Quota exceeded for gemini-2.5-flash\"}}", Encoding.UTF8, "application/json")
                };
            }

            // Groq answers cleanly with HTTP 200
            const string groqOk = """
            {
              "choices": [{
                "message": {
                  "role": "assistant",
                  "content": "Hello! I am RetailOS AI Agent running smoothly on Groq backup. How can I help your store today?"
                }
              }]
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(groqOk, Encoding.UTF8, "application/json")
            };
        });

        var settings = new AiSettings
        {
            Provider = "Gemini",
            FallbackProviders = ["Groq"],
            QuotaCooldownMinutes = 10,
            Gemini = new ProviderEndpointConfig
            {
                Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                ModelId = "gemini-2.5-flash",
                ApiKey = "test-gemini-key"
            },
            Groq = new ProviderEndpointConfig
            {
                Endpoint = "https://api.groq.com/openai/v1/chat/completions",
                ModelId = "llama-3.3-70b-versatile",
                ApiKey = "test-groq-key"
            }
        };

        var trainedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "POS.AI", "TrainedModels"));
        settings.ModelsDirectory = trainedDir;
        var optSettings = Options.Create(settings);

        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient("PosAiLlmClient").Returns(_ => new HttpClient(handler, disposeHandler: false));

        var categorizer = Substitute.For<IProductCategorizerService>();
        categorizer.GetStatus().Returns(new MlModelStatusDto("product-categorizer", "Categorizer", "Multiclass", true, "", DateTimeOffset.UtcNow, 0.95, "MicroAccuracy", 10));
        var forecaster = Substitute.For<IInventoryForecasterService>();
        forecaster.GetStatus().Returns(new MlModelStatusDto("demand-forecaster", "Forecaster", "SSA", true, "", DateTimeOffset.UtcNow, 0.90, "HorizonDays", 10));
        var intentClassifier = new IntentClassifierService(optSettings, NullLogger<IntentClassifierService>.Instance);

        var chatClient = new MultiProviderChatClient(
            httpFactory,
            optSettings,
            categorizer,
            forecaster,
            NullLogger<MultiProviderChatClient>.Instance,
            intentClassifier);

        chatClient.ResetFailoverCooldowns();
        try
        {
            var orchestrator = BuildOrchestrator(
                out _, out _,
                isSuperAdmin: false,
                customSettings: settings,
                httpHandler: handler,
                existingChatClient: chatClient);

            // Act
            var resp = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Hello there!"));
            var statusAfter = chatClient.GetSystemStatus();

            // Assert: Tried Gemini (429), immediately failed over to Groq (200) on the very same request
            handler.RequestedUris.Should().HaveCount(2);
            handler.RequestedUris[0]!.Host.Should().Contain("googleapis.com");
            handler.RequestedUris[1]!.Host.Should().Contain("groq.com");

            resp.ProviderUsed.Should().Contain("Groq").And.Contain("Auto-Failover");
            resp.Reply.Should().Contain("Groq backup");

            statusAfter.HasApiKeyConfigured.Should().BeTrue();
            statusAfter.IsFailoverActive.Should().BeTrue();
            statusAfter.EffectiveProvider.Should().Be("Groq");
            statusAfter.FailoverReason.Should().Contain("Gemini");
        }
        finally
        {
            chatClient.ResetFailoverCooldowns();
        }
    }

    [Fact]
    public async Task RetailAgent_NativeLlmToolCalling_EnforcesSuperAdminReadOnlyPolicyInCSharp()
    {
        // Arrange: Even if a live LLM emits a write tool_call for a SuperAdmin, C# blocks execution
        var handler = new StubHttpMessageHandler((_, callIdx) =>
        {
            if (callIdx == 1)
            {
                const string writeToolCall = """
                {
                  "choices": [{
                    "message": {
                      "role": "assistant",
                      "content": null,
                      "tool_calls": [{
                        "id": "call_create_gc",
                        "type": "function",
                        "function": {
                          "name": "DraftBatchGiftCards",
                          "arguments": "{\"quantity\":1,\"initialValue\":10000}"
                        }
                      }]
                    }
                  }]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(writeToolCall, Encoding.UTF8, "application/json")
                };
            }

            const string refusalReply = """
            {
              "choices": [{
                "message": {
                  "role": "assistant",
                  "content": "As a System Super Admin, you have read-only oversight over tenant gift cards and cannot issue new cards."
                }
              }]
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(refusalReply, Encoding.UTF8, "application/json")
            };
        });

        var settings = new AiSettings
        {
            Provider = "Gemini",
            Gemini = new ProviderEndpointConfig
            {
                Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                ModelId = "gemini-2.5-flash",
                ApiKey = "test-gemini-key"
            }
        };

        var orchestrator = BuildOrchestrator(out _, out _, isSuperAdmin: true, customSettings: settings, httpHandler: handler);

        // Act
        var resp = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("create a giftcard with 10k"));

        // Assert
        resp.ExecutedTools.Should().Contain("PolicyGuard.SuperAdminReadOnly");
        resp.ExecutedTools.Should().NotContain(t => t.Contains("DraftBatchGiftCards"));
        resp.ActionCards.Should().BeEmpty();
        resp.Reply.Should().Contain("read-only oversight");
    }

    [Fact]
    public async Task MlNet_IntentClassifier_TrainsPersistsZip_AndPredictsRetailIntents()
    {
        // Arrange
        var trainedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "POS.AI", "TrainedModels"));
        var settings = Options.Create(new AiSettings { ModelsDirectory = trainedDir });
        var intentSvc = new IntentClassifierService(settings, NullLogger<IntentClassifierService>.Instance);

        // Act
        var trainResult = await intentSvc.TrainModelAsync();
        var freezePred = await intentSvc.PredictIntentAsync("please put card GC-MAI-620001 on hold immediately");
        var topUpPred = await intentSvc.PredictIntentAsync("fund gift card GC-MAI-620001 with 20k");

        // Assert
        trainResult.TrainingSamples.Should().BeGreaterThan(20);
        File.Exists(trainResult.ArtifactPath).Should().BeTrue();
        freezePred.Intent.Should().Be("GiftCardFreeze");
        topUpPred.Intent.Should().Be("GiftCardRecharge");
    }

    [Fact]
    public async Task RetailAgent_PreferredProviderGroq_And_OfflineMode_HonorUserModelChoice()
    {
        // Arrange
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            const string okJson = """
            {
              "choices": [{
                "message": {
                  "role": "assistant",
                  "content": "Answered directly by Groq!"
                }
              }]
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(okJson, Encoding.UTF8, "application/json")
            };
        });

        var settings = new AiSettings
        {
            Provider = "Gemini",
            FallbackProviders = ["Groq"],
            Gemini = new ProviderEndpointConfig
            {
                Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                ModelId = "gemini-3.5-flash-lite",
                ApiKey = "test-gemini-key"
            },
            Groq = new ProviderEndpointConfig
            {
                Endpoint = "https://api.groq.com/openai/v1/chat/completions",
                ModelId = "openai/gpt-oss-120b",
                ApiKey = "test-groq-key"
            }
        };

        var orchestrator = BuildOrchestrator(out _, out _, isSuperAdmin: false, customSettings: settings, httpHandler: handler);

        // Act 1: Explicitly choose Groq
        var groqResp = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Hello!", PreferredProvider: "Groq"));

        // Act 2: Explicitly choose Offline (must make ZERO additional HTTP requests!)
        var countBeforeOffline = handler.RequestedUris.Count;
        var offlineResp = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Hello!", PreferredProvider: "Offline"));

        // Assert
        handler.RequestedUris.Should().HaveCount(1);
        handler.RequestedUris[0]!.Host.Should().Contain("groq.com");
        groqResp.ProviderUsed.Should().Contain("Groq");
        groqResp.Reply.Should().Contain("Groq");

        handler.RequestedUris.Count.Should().Be(countBeforeOffline);
        offlineResp.ProviderUsed.Should().Be("Offline ML.NET");
    }

    [Fact]
    public async Task RetailAgent_AllCloudProvidersQuotaExhausted_ReturnsQuotaAlertBannerAndStatusFlags()
    {
        // Arrange: Both Gemini and Groq return HTTP 429 quota exceeded
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("{\"error\":{\"message\":\"Token quota exceeded\"}}", Encoding.UTF8, "application/json")
            });

        var settings = new AiSettings
        {
            Provider = "Gemini",
            FallbackProviders = ["Groq"],
            QuotaCooldownMinutes = 10,
            Gemini = new ProviderEndpointConfig
            {
                Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                ModelId = "gemini-3.5-flash-lite",
                ApiKey = "test-gemini-key"
            },
            Groq = new ProviderEndpointConfig
            {
                Endpoint = "https://api.groq.com/openai/v1/chat/completions",
                ModelId = "openai/gpt-oss-120b",
                ApiKey = "test-groq-key"
            }
        };

        var trainedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "POS.AI", "TrainedModels"));
        settings.ModelsDirectory = trainedDir;
        var optSettings = Options.Create(settings);

        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient("PosAiLlmClient").Returns(_ => new HttpClient(handler, disposeHandler: false));

        var categorizer = Substitute.For<IProductCategorizerService>();
        categorizer.GetStatus().Returns(new MlModelStatusDto("product-categorizer", "Categorizer", "Multiclass", true, "", DateTimeOffset.UtcNow, 0.95, "MicroAccuracy", 10));
        var forecaster = Substitute.For<IInventoryForecasterService>();
        forecaster.GetStatus().Returns(new MlModelStatusDto("demand-forecaster", "Forecaster", "SSA", true, "", DateTimeOffset.UtcNow, 0.90, "HorizonDays", 10));
        var intentClassifier = new IntentClassifierService(optSettings, NullLogger<IntentClassifierService>.Instance);

        var chatClient = new MultiProviderChatClient(
            httpFactory, optSettings, categorizer, forecaster, NullLogger<MultiProviderChatClient>.Instance, intentClassifier);

        chatClient.ResetFailoverCooldowns();
        try
        {
            var orchestrator = BuildOrchestrator(out _, out _, isSuperAdmin: false, customSettings: settings, httpHandler: handler, existingChatClient: chatClient);

            // Act
            var resp = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Hello!"));
            var status = chatClient.GetSystemStatus();

            // Assert: Surfaces unmistakable quota exhausted warning + falls back cleanly to Offline ML.NET
            resp.IsQuotaWarning.Should().BeTrue();
            resp.AllCloudQuotasExhausted.Should().BeTrue();
            resp.QuotaAlertBanner.Should().Contain("Token quota exhausted");
            resp.ProviderUsed.Should().Contain("Offline ML.NET");

            status.AllCloudQuotasExhausted.Should().BeTrue();
            status.AvailableProviders.First(p => p.Name == "Gemini").IsQuotaExhausted.Should().BeTrue();
            status.AvailableProviders.First(p => p.Name == "Groq").IsQuotaExhausted.Should().BeTrue();
        }
        finally
        {
            chatClient.ResetFailoverCooldowns();
        }
    }
}
