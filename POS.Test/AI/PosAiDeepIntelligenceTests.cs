using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.AI;
using NSubstitute;
using POS.AI.Agents;
using POS.AI.Agents.Tools;
using POS.AI.History;
using POS.AI.Models;
using POS.AI.Providers;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.AI;

public class PosAiDeepIntelligenceTests
{
    private static DeepSystemIntelligenceAiTools BuildDeepTools(
        IEnumerable<Product>? products = null,
        IEnumerable<ProductVariant>? variants = null,
        IEnumerable<ProductBarcode>? barcodes = null,
        IEnumerable<StoreProductOverride>? overrides = null,
        IEnumerable<Inventory>? inventories = null,
        IEnumerable<InventoryOrder>? orders = null,
        IEnumerable<StockMovement>? movements = null,
        IEnumerable<Category>? categories = null,
        IEnumerable<Customer>? customers = null,
        IEnumerable<GiftCard>? giftCards = null,
        IEnumerable<GiftCardTransaction>? giftCardTxs = null,
        IEnumerable<Staff>? staff = null,
        IEnumerable<Terminal>? terminals = null,
        IEnumerable<TillSession>? tillSessions = null,
        IEnumerable<Transaction>? transactions = null,
        IEnumerable<AuditLog>? auditLogs = null,
        IEnumerable<Store>? stores = null,
        Guid? tenantId = null,
        string systemRole = "TenantAdmin")
    {
        var prodRepo = Substitute.For<IProductRepository>();
        prodRepo.GetQueryable().Returns((products ?? []).AsQueryable());

        var varRepo = Substitute.For<IProductVariantRepository>();
        varRepo.GetQueryable().Returns((variants ?? []).AsQueryable());

        var bcRepo = Substitute.For<IProductBarcodeRepository>();
        bcRepo.GetQueryable().Returns((barcodes ?? []).AsQueryable());

        var ovRepo = Substitute.For<IStoreProductOverrideRepository>();
        ovRepo.GetQueryable().Returns((overrides ?? []).AsQueryable());

        var invRepo = Substitute.For<IInventoryRepository>();
        invRepo.GetQueryable().Returns((inventories ?? []).AsQueryable());

        var ordRepo = Substitute.For<IInventoryOrderRepository>();
        ordRepo.GetQueryable().Returns((orders ?? []).AsQueryable());

        var movRepo = Substitute.For<IStockMovementRepository>();
        movRepo.GetQueryable().Returns((movements ?? []).AsQueryable());

        var catRepo = Substitute.For<ICategoryRepository>();
        catRepo.GetQueryable().Returns((categories ?? []).AsQueryable());

        var custRepo = Substitute.For<ICustomerRepository>();
        custRepo.GetQueryable().Returns((customers ?? []).AsQueryable());

        var gcRepo = Substitute.For<IGiftCardRepository>();
        gcRepo.GetQueryable().Returns((giftCards ?? []).AsQueryable());

        var gcTxRepo = Substitute.For<IGiftCardTransactionRepository>();
        gcTxRepo.GetQueryable().Returns((giftCardTxs ?? []).AsQueryable());

        var staffRepo = Substitute.For<IStaffRepository>();
        staffRepo.GetQueryable().Returns((staff ?? []).AsQueryable());

        var termRepo = Substitute.For<ITerminalRepository>();
        termRepo.GetQueryable().Returns((terminals ?? []).AsQueryable());

        var tillRepo = Substitute.For<ITillSessionRepository>();
        tillRepo.GetQueryable().Returns((tillSessions ?? []).AsQueryable());

        var txRepo = Substitute.For<ITransactionRepository>();
        txRepo.GetQueryable().Returns((transactions ?? []).AsQueryable());

        var auditRepo = Substitute.For<IAuditLogRepository>();
        auditRepo.GetQueryable().Returns((auditLogs ?? []).AsQueryable());

        var storeRepo = Substitute.For<IStoreRepository>();
        storeRepo.GetQueryable().Returns((stores ?? []).AsQueryable());

        var ctx = Substitute.For<ITenantContext>();
        ctx.TenantId.Returns(tenantId ?? Guid.NewGuid());
        ctx.SystemRole.Returns(systemRole);
        ctx.IsSuperAdmin.Returns(systemRole == "SuperAdmin");

        return new DeepSystemIntelligenceAiTools(
            prodRepo, varRepo, bcRepo, ovRepo, invRepo, ordRepo, movRepo,
            catRepo, custRepo, gcRepo, gcTxRepo, staffRepo, termRepo, tillRepo,
            txRepo, auditRepo, storeRepo, ctx);
    }

    [Fact]
    public async Task PosAi_DeepProduct360_ReturnsPerStoreStockPricesBarcodesExpiryAndDeliveryOrigin()
    {
        var tenantId = Guid.NewGuid();
        var cat = new Category { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Dairy & Beverages", Slug = "dairy-beverages" };
        var lagos = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAGAIR", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var ogun = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "OGUAIR", Name = "ogun airealtage mall", Address = "Abeokuta", City = "Ogun", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };

        var product = new Product { Id = Guid.NewGuid(), TenantId = tenantId, CategoryId = cat.Id, Category = cat, MasterSku = "SKU-DAI-FAN-693", Name = "fanta", Brand = "Coca-Cola", IsActive = true };
        var variant = new ProductVariant { Id = Guid.NewGuid(), TenantId = tenantId, ProductId = product.Id, Product = product, Barcode = "5449000011527", Sku = "SKU-DAI-FAN-693", BasePrice = 450m, CostPrice = 400m, IsActive = true };
        product.Variants.Add(variant);

        var extraBarcode = new ProductBarcode { Id = Guid.NewGuid(), TenantId = tenantId, VariantId = variant.Id, BarcodeValue = "5449000099999" };
        variant.Barcodes.Add(extraBarcode);

        var ogunPriceOverride = new StoreProductOverride { Id = Guid.NewGuid(), TenantId = tenantId, ProductId = product.Id, StoreId = ogun.Id, Store = ogun, Price = 480m };
        product.StoreOverrides.Add(ogunPriceOverride);

        var lagosInv = new Inventory { Id = Guid.NewGuid(), TenantId = tenantId, VariantId = variant.Id, StoreId = lagos.Id, Store = lagos, QuantityOnHand = 30000, QuantityReserved = 0, ReorderPoint = 50 };
        var batch = new InventoryBatch
        {
            Id = Guid.NewGuid(), TenantId = tenantId, InventoryId = lagosInv.Id, VariantId = variant.Id, StoreId = lagos.Id, Store = lagos,
            BatchNumber = "BCH-FAN-2026A", QuantityOnHand = 30000, ExpiryDate = DateTimeOffset.UtcNow.AddDays(20)
        };
        lagosInv.Batches.Add(batch);

        var ogunInv = new Inventory { Id = Guid.NewGuid(), TenantId = tenantId, VariantId = variant.Id, StoreId = ogun.Id, Store = ogun, QuantityOnHand = 20000, QuantityReserved = 0, ReorderPoint = 50 };

        var delivery = new InventoryOrder
        {
            Id = Guid.NewGuid(), TenantId = tenantId, OrderNumber = "INV-20261210-001",
            Type = InventoryOrderType.HqToStore, Status = InventoryOrderStatus.Received,
            DestinationStoreId = lagos.Id, DestinationStore = lagos, CreatedByStaffId = Guid.NewGuid(),
            DriverName = "Samuel Adeyemi", VehiclePlateNumber = "KJA-452-XY", ReceivedAt = DateTimeOffset.UtcNow.AddDays(-2),
            Items = [new InventoryOrderItem { Id = Guid.NewGuid(), InventoryOrderId = Guid.NewGuid(), VariantId = variant.Id, QuantityOrdered = 30000, QuantityReceived = 30000, BatchNumber = "BCH-FAN-2026A", ExpiryDate = batch.ExpiryDate }]
        };

        var tools = BuildDeepTools(
            products: [product], variants: [variant], barcodes: [extraBarcode], overrides: [ogunPriceOverride],
            inventories: [lagosInv, ogunInv], orders: [delivery], stores: [lagos, ogun], tenantId: tenantId);

        // Act
        var profile = await tools.InspectProductDeepDetailsAsync("Fanta");

        // Assert
        profile.Found.Should().BeTrue();
        profile.TotalQuantityAvailable.Should().Be(50000);
        profile.Barcodes.Should().Contain("5449000011527").And.Contain("5449000099999");
        profile.StoreBreakdowns.Should().HaveCount(2);
        profile.StoreBreakdowns.First(s => s.StoreName.Contains("lagos")).SellingPrice.Should().Be(450m);
        profile.StoreBreakdowns.First(s => s.StoreName.Contains("ogun")).SellingPrice.Should().Be(480m);
        profile.StoreBreakdowns.First(s => s.StoreName.Contains("ogun")).HasStorePriceOverride.Should().BeTrue();
        profile.Batches.Should().ContainSingle(b => b.BatchNumber == "BCH-FAN-2026A" && b.ExpiryStatus == "Expiring Soon");
        profile.DeliveryHistory.Should().ContainSingle(d => d.DeliveredFrom == "Central HQ Warehouse" && d.DriverName == "Samuel Adeyemi");
    }

    [Fact]
    public async Task PosAi_DeepCustomer360_FindsCustomerByNameWithGiftCardsAndPurchases()
    {
        var tenantId = Guid.NewGuid();
        var store = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var staff = new Staff { Id = Guid.NewGuid(), TenantId = tenantId, EmployeeNo = "EMP-01", FirstName = "Ada", LastName = "Obi", Email = "ada@store.com", PinHash = "x", PasswordHash = "x", RoleId = Guid.NewGuid(), HiredAt = DateOnly.FromDateTime(DateTime.UtcNow), IsActive = true };
        var customer = new Customer { Id = Guid.NewGuid(), TenantId = tenantId, FirstName = "Fayokemi", LastName = "Musa", Phone = "07055867877", Email = "musa@mail.com", LoyaltyCardNo = "RT-LOY-142613", Tier = CustomerTier.Gold, PointsBalance = 420, RegisteredStore = store, IsActive = true };
        var card = new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-LAG-001", Balance = 15000m, InitialValue = 20000m, CustomerId = customer.Id, Customer = customer, IssuingStore = store, IsActive = true };
        customer.GiftCards.Add(card);

        var tx = new Transaction
        {
            Id = Guid.NewGuid(), ReceiptNumber = "RCP-1001", SessionId = Guid.NewGuid(), StoreId = store.Id, Store = store,
            CashierId = staff.Id, Cashier = staff, CustomerId = customer.Id, Customer = customer,
            Status = TransactionStatus.Completed, GrandTotal = 9000m,
            Payments = [new Payment { Id = Guid.NewGuid(), TransactionId = Guid.NewGuid(), Method = PaymentMethod.GiftCard, GiftCardId = card.Id, GiftCard = card, Amount = 9000m }],
            Items = [new TransactionItem { Id = Guid.NewGuid(), TransactionId = Guid.NewGuid(), ProductName = "Fanta", Quantity = 20, UnitPrice = 450m, OriginalPrice = 450m, LineTotal = 9000m }]
        };

        var tools = BuildDeepTools(customers: [customer], giftCards: [card], transactions: [tx], stores: [store], tenantId: tenantId);

        // Act
        var res = await tools.InspectCustomerDeepProfileAsync("Musa");

        // Assert
        res.Found.Should().BeTrue();
        res.FullName.Should().Be("Fayokemi Musa");
        res.PointsBalance.Should().Be(420);
        res.LifetimeSpend.Should().Be(9000m);
        res.LinkedGiftCards.Should().ContainSingle(c => c.CardNumber == "GC-LAG-001" && c.Balance == 15000m);
        res.RecentPurchases.Should().ContainSingle(p => p.ReceiptNumber == "RCP-1001" && p.CashierName == "Ada Obi");
    }

    [Fact]
    public async Task PosAi_StaffAndTerminalLeaderboards_RankBestSellersAccurately()
    {
        var tenantId = Guid.NewGuid();
        var store = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var role = new Role { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Cashier", SystemRole = SystemRole.Cashier };

        var staff1 = new Staff { Id = Guid.NewGuid(), TenantId = tenantId, EmployeeNo = "EMP-01", FirstName = "Tunde", LastName = "Bakare", Email = "tunde@pos.com", PinHash = "x", PasswordHash = "x", RoleId = role.Id, Role = role, StoreId = store.Id, Store = store, HiredAt = DateOnly.FromDateTime(DateTime.UtcNow), IsActive = true };
        var staff2 = new Staff { Id = Guid.NewGuid(), TenantId = tenantId, EmployeeNo = "EMP-02", FirstName = "Chidinma", LastName = "Okafor", Email = "chi@pos.com", PinHash = "x", PasswordHash = "x", RoleId = role.Id, Role = role, StoreId = store.Id, Store = store, HiredAt = DateOnly.FromDateTime(DateTime.UtcNow), IsActive = true };

        var term1 = new Terminal { Id = Guid.NewGuid(), StoreId = store.Id, Store = store, TerminalCode = "POS-01", Label = "Front Lane 1", Status = TerminalStatus.Online };
        var term2 = new Terminal { Id = Guid.NewGuid(), StoreId = store.Id, Store = store, TerminalCode = "POS-02", Label = "Express Lane 2", Status = TerminalStatus.Online };

        var sess1 = new TillSession { Id = Guid.NewGuid(), TerminalId = term1.Id, Terminal = term1, StaffId = staff1.Id, Staff = staff1, Status = SessionStatus.Open };
        var sess2 = new TillSession { Id = Guid.NewGuid(), TerminalId = term2.Id, Terminal = term2, StaffId = staff2.Id, Staff = staff2, Status = SessionStatus.Open };

        var txs = new[]
        {
            new Transaction { Id = Guid.NewGuid(), ReceiptNumber = "R1", SessionId = sess2.Id, Session = sess2, StoreId = store.Id, Store = store, CashierId = staff2.Id, Cashier = staff2, Status = TransactionStatus.Completed, Type = TransactionType.Sale, GrandTotal = 125000m },
            new Transaction { Id = Guid.NewGuid(), ReceiptNumber = "R2", SessionId = sess1.Id, Session = sess1, StoreId = store.Id, Store = store, CashierId = staff1.Id, Cashier = staff1, Status = TransactionStatus.Completed, Type = TransactionType.Sale, GrandTotal = 45000m }
        };

        var tools = BuildDeepTools(staff: [staff1, staff2], terminals: [term1, term2], tillSessions: [sess1, sess2], transactions: txs, stores: [store], tenantId: tenantId);

        // Act
        var staffBoard = await tools.GetStaffPerformanceLeaderboardAsync(30);
        var termBoard = await tools.GetTerminalPerformanceLeaderboardAsync(30);

        // Assert
        staffBoard.TopSellerName.Should().Be("Chidinma Okafor");
        staffBoard.TopSellerRevenue.Should().Be(125000m);
        termBoard.TopTerminalLabel.Should().Be("Express Lane 2");
        termBoard.TopTerminalRevenue.Should().Be(125000m);
    }

    [Fact]
    public async Task PosAi_PurchaseForensicsAndAuditLogs_IdentifyCashierCardRegisteredVsAnonymousAndWhoDidWhat()
    {
        var tenantId = Guid.NewGuid();
        var store = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var cashier = new Staff { Id = Guid.NewGuid(), TenantId = tenantId, EmployeeNo = "EMP-09", FirstName = "Kemi", LastName = "Ade", Email = "kemi@pos.com", PinHash = "x", PasswordHash = "x", RoleId = Guid.NewGuid(), HiredAt = DateOnly.FromDateTime(DateTime.UtcNow), IsActive = true };
        var term = new Terminal { Id = Guid.NewGuid(), StoreId = store.Id, Store = store, TerminalCode = "POS-01", Label = "Counter 1", Status = TerminalStatus.Online };
        var sess = new TillSession { Id = Guid.NewGuid(), TerminalId = term.Id, Terminal = term, StaffId = cashier.Id, Staff = cashier };
        var regCustomer = new Customer { Id = Guid.NewGuid(), TenantId = tenantId, FirstName = "Faruq", LastName = "Lemboye", Phone = "08023456789" };

        var regCard = new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-REG-01", Balance = 5000m, InitialValue = 10000m, CustomerId = regCustomer.Id, Customer = regCustomer, IsActive = true };
        var anonCard = new GiftCard { Id = Guid.NewGuid(), TenantId = tenantId, CardNumber = "GC-ANON-02", Balance = 2000m, InitialValue = 5000m, CustomerId = null, IsActive = true };

        var txRegistered = new Transaction
        {
            Id = Guid.NewGuid(), ReceiptNumber = "RCP-REG", SessionId = sess.Id, Session = sess, StoreId = store.Id, Store = store,
            CashierId = cashier.Id, Cashier = cashier, CustomerId = regCustomer.Id, Customer = regCustomer,
            Status = TransactionStatus.Completed, GrandTotal = 5000m,
            Payments = [new Payment { Id = Guid.NewGuid(), TransactionId = Guid.NewGuid(), Method = PaymentMethod.GiftCard, GiftCardId = regCard.Id, GiftCard = regCard, Amount = 5000m }]
        };
        var txAnonymous = new Transaction
        {
            Id = Guid.NewGuid(), ReceiptNumber = "RCP-ANON", SessionId = sess.Id, Session = sess, StoreId = store.Id, Store = store,
            CashierId = cashier.Id, Cashier = cashier, CustomerId = null,
            Status = TransactionStatus.Completed, GrandTotal = 3000m,
            Payments = [new Payment { Id = Guid.NewGuid(), TransactionId = Guid.NewGuid(), Method = PaymentMethod.GiftCard, GiftCardId = anonCard.Id, GiftCard = anonCard, Amount = 3000m }]
        };

        var auditDoc = JsonDocument.Parse("{\"BasePrice\":{\"old\":400,\"new\":450}}");
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(), TenantId = tenantId, StoreId = store.Id, Store = store, UserId = cashier.Id, User = cashier,
            Action = AuditAction.Update, EntityType = "ProductVariant", EntityId = "SKU-DAI-FAN-693", Changes = auditDoc
        };

        var tools = BuildDeepTools(transactions: [txRegistered, txAnonymous], auditLogs: [auditLog], stores: [store], tenantId: tenantId);

        // Act
        var forensics = await tools.InspectPurchaseAndCardForensicsAsync(null, 20);
        var anonOnly = await tools.InspectPurchaseAndCardForensicsAsync("anonymous", 20);
        var audit = await tools.InspectAuditLogsDeepAsync("Kemi", 10);

        // Assert
        forensics.RegisteredCustomerCount.Should().Be(1);
        forensics.AnonymousBuyerCount.Should().Be(1);
        forensics.Records.Should().Contain(r => r.ReferenceNumber == "RCP-REG" && r.BuyerType == "Registered Customer" && r.StaffName == "Kemi Ade");
        anonOnly.Records.Should().ContainSingle(r => r.ReferenceNumber == "RCP-ANON" && r.BuyerType == "Anonymous / Walk-in" && r.PaymentDetails[0].Contains("Anonymous Card"));

        audit.TotalEntries.Should().Be(1);
        audit.Entries[0].ActorName.Should().Be("Kemi Ade");
        audit.Entries[0].ChangesSummary.Should().Contain("BasePrice: 400 → 450");
    }

    [Fact]
    public async Task PosAi_OfflineFallback_HandlesFantaStockAndPriceAndListOfProductsAccurately()
    {
        var deepTools = Substitute.For<IDeepSystemIntelligenceAiTools>();
        deepTools.InspectProductDeepDetailsAsync("Fanta", Arg.Any<CancellationToken>())
            .Returns(new AiProductDeepProfileDto(
                Found: true, ProductId: Guid.NewGuid(), Name: "fanta", MasterSku: "SKU-DAI-FAN-693", CategoryName: "Dairy & Beverages",
                Brand: null, Description: null, IsActive: true, BasePrice: 450m, CostPrice: 400m, RollPrice: null, PackPrice: null, TaxRate: 7.5m,
                TotalQuantityOnHand: 50000, TotalQuantityAvailable: 50000, TotalRetailValuation: 22500000m, TotalCostValuation: 20000000m,
                Barcodes: ["SKU-DAI-FAN-693"], StoreBreakdowns: [], Batches: [], DeliveryHistory: [], RecentMovements: [], OtherMatchedProducts: [],
                Summary: "fanta has 50,000 units across lagos airealtage mall (30,000 @ ₦450.00) and ogun airealtage mall (20,000 @ ₦450.00)."));

        var marketingTools = Substitute.For<IMarketingAndSupplyChainAiTools>();
        marketingTools.ListProductsAsync(null, Arg.Any<CancellationToken>())
            .Returns(new AiProductListReportDto(1, 1, [new AiProductListItemDto(Guid.NewGuid(), "fanta", "SKU-DAI-FAN-693", "Dairy & Beverages", 450m, true)], "Found 1 product(s): fanta (SKU-DAI-FAN-693) @ ₦450.00."));

        var providerMgr = Substitute.For<IAiProviderManager>();
        providerMgr.HasAnyLiveProviderConfigured().Returns(false);

        var ctx = Substitute.For<ITenantContext>();
        ctx.IsSuperAdmin.Returns(false);

        var orchestrator = new PosCopilotOrchestrator(
            [],
            Substitute.For<IGiftCardAiTools>(),
            Substitute.For<IOnboardingAiTools>(),
            Substitute.For<ICatalogInventoryAiTools>(),
            Substitute.For<IAnalyticsAndOperationsAiTools>(),
            Substitute.For<ITenantAndDirectoryAiTools>(),
            ctx,
            Substitute.For<IChatClient>(),
            providerMgr,
            marketingTools: marketingTools,
            deepTools: deepTools);

        // Act: Exact 3 prompts from user's screenshots!
        var r1 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("What's the stock level of Fanta products for all stores and how much does each store sells the product", PreferredProvider: "Offline"));
        var r2 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("Fanta stock level", PreferredProvider: "Offline"));
        var r3 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("List of products", PreferredProvider: "Offline"));

        // Assert
        r1.ExecutedTools.Should().Contain("DeepSystemIntelligenceAiTools.InspectProductDeepDetails");
        r1.Reply.Should().Contain("50,000 units");
        r1.ActionCards.Should().ContainSingle(c => c.CardType == "ProductDeepProfile");

        r2.ExecutedTools.Should().Contain("DeepSystemIntelligenceAiTools.InspectProductDeepDetails");
        r2.Reply.Should().Contain("50,000 units");

        r3.ExecutedTools.Should().Contain("MarketingAndSupplyChainAiTools.ListProducts");
        r3.Reply.Should().Contain("fanta");
        r3.ActionCards.Should().ContainSingle(c => c.CardType == "ProductCatalogList");
    }

    [Fact]
    public async Task PosAi_RoleGuardrails_CashierRedactsCostsAndBlocksManagementReports()
    {
        var tenantId = Guid.NewGuid();
        var lagos = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var product = new Product { Id = Guid.NewGuid(), TenantId = tenantId, MasterSku = "SKU-FAN-1", Name = "fanta", IsActive = true };
        var variant = new ProductVariant { Id = Guid.NewGuid(), TenantId = tenantId, ProductId = product.Id, Product = product, Barcode = "111222", Sku = "SKU-FAN-1", BasePrice = 450m, CostPrice = 400m, IsActive = true };
        product.Variants.Add(variant);
        var inv = new Inventory { Id = Guid.NewGuid(), TenantId = tenantId, VariantId = variant.Id, StoreId = lagos.Id, Store = lagos, QuantityOnHand = 100 };

        var cashierTools = BuildDeepTools(products: [product], variants: [variant], inventories: [inv], stores: [lagos], tenantId: tenantId, systemRole: "Cashier");

        // Act: Cashier looks up Fanta (allowed) vs management reports (blocked)
        var prod = await cashierTools.InspectProductDeepDetailsAsync("fanta");
        Func<Task> staffAct = () => cashierTools.GetStaffPerformanceLeaderboardAsync(30);
        Func<Task> tillAct = () => cashierTools.InspectTillSessionsDeepAsync();
        Func<Task> auditAct = () => cashierTools.InspectAuditLogsDeepAsync();

        // Assert: Selling price & stock visible; cost price & margins redacted; management reports blocked
        prod.Found.Should().BeTrue();
        prod.BasePrice.Should().Be(450m);
        prod.TotalQuantityAvailable.Should().Be(100);
        prod.CostPrice.Should().BeNull();
        prod.TotalCostValuation.Should().Be(0m);
        prod.StoreBreakdowns[0].CostPrice.Should().BeNull();
        prod.StoreBreakdowns[0].MarginPercent.Should().Be(0m);

        await staffAct.Should().ThrowAsync<UnauthorizedAccessException>();
        await tillAct.Should().ThrowAsync<UnauthorizedAccessException>();
        await auditAct.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task PosAi_ProactiveDailyBriefing_SurfacesExpiryLowStockDeliveriesAndCashVariance()
    {
        var tenantId = Guid.NewGuid();
        var store = new Store { Id = Guid.NewGuid(), TenantId = tenantId, Code = "LAG", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true };
        var prod = new Product { Id = Guid.NewGuid(), TenantId = tenantId, MasterSku = "SKU-1", Name = "Milk", IsActive = true };
        var variant = new ProductVariant { Id = Guid.NewGuid(), TenantId = tenantId, ProductId = prod.Id, Product = prod, Barcode = "111", Sku = "SKU-1", BasePrice = 1000m, IsActive = true };
        var inv = new Inventory { Id = Guid.NewGuid(), TenantId = tenantId, VariantId = variant.Id, Variant = variant, StoreId = store.Id, Store = store, QuantityOnHand = 5, ReorderPoint = 20 };
        inv.Batches.Add(new InventoryBatch { Id = Guid.NewGuid(), TenantId = tenantId, InventoryId = inv.Id, VariantId = variant.Id, StoreId = store.Id, BatchNumber = "B1", QuantityOnHand = 5, ExpiryDate = DateTimeOffset.UtcNow.AddDays(5) });

        var pendingOrder = new InventoryOrder { Id = Guid.NewGuid(), TenantId = tenantId, OrderNumber = "INV-TRANSIT-1", Type = InventoryOrderType.HqToStore, Status = InventoryOrderStatus.Dispatched, DestinationStoreId = store.Id, CreatedByStaffId = Guid.NewGuid() };
        var varianceTill = new TillSession { Id = Guid.NewGuid(), TerminalId = Guid.NewGuid(), StaffId = Guid.NewGuid(), Status = SessionStatus.Closed, OpeningFloat = 10000m, Variance = -7500m, OpenedAt = DateTimeOffset.UtcNow.AddHours(-6) };

        var mgrTools = BuildDeepTools(inventories: [inv], orders: [pendingOrder], tillSessions: [varianceTill], stores: [store], tenantId: tenantId, systemRole: "Manager");
        var cashierTools = BuildDeepTools(inventories: [inv], orders: [pendingOrder], tillSessions: [varianceTill], stores: [store], tenantId: tenantId, systemRole: "Cashier");

        var mgrBrief = await mgrTools.GetProactiveDailyBriefingAsync();
        var cashierBrief = await cashierTools.GetProactiveDailyBriefingAsync();

        mgrBrief.ExpiringWithin14DaysCount.Should().Be(1);
        mgrBrief.StockoutRiskCount.Should().Be(1);
        mgrBrief.PendingDeliveryCount.Should().Be(1);
        mgrBrief.CashVarianceCount.Should().Be(1);
        mgrBrief.TotalAlerts.Should().Be(4);

        // Cashier sees stock/expiry/delivery alerts, NEVER till cash variances
        cashierBrief.CashVarianceCount.Should().Be(0);
        cashierBrief.TotalAlerts.Should().Be(3);
    }

    [Fact]
    public async Task PosAi_VisionInvoiceScanMatcher_MatchesExistingSkusAndFlagsNewProducts()
    {
        var tenantId = Guid.NewGuid();
        var prod = new Product { Id = Guid.NewGuid(), TenantId = tenantId, MasterSku = "SKU-DAI-FAN-693", Name = "fanta", IsActive = true };
        var variant = new ProductVariant { Id = Guid.NewGuid(), TenantId = tenantId, ProductId = prod.Id, Product = prod, Barcode = "5449000", Sku = "SKU-DAI-FAN-693", BasePrice = 450m, CostPrice = 400m, IsActive = true };
        prod.Variants.Add(variant);

        var tools = BuildDeepTools(products: [prod], variants: [variant], tenantId: tenantId);
        var extractedJson = "[{\"name\":\"Fanta\",\"quantity\":120,\"unitCost\":390,\"batchNumber\":\"BCH-99\",\"expiryDate\":\"2027-08-01\"},{\"name\":\"Maltina Can\",\"quantity\":48,\"unitCost\":500}]";

        var draft = await tools.MatchExtractedInvoiceItemsAsync("NBC Bottling", "INV-8821", extractedJson);

        draft.TotalLinesExtracted.Should().Be(2);
        draft.MatchedCatalogCount.Should().Be(1);
        draft.NewProductCount.Should().Be(1);
        draft.Lines[0].ExistsInCatalog.Should().BeTrue();
        draft.Lines[0].MatchedSku.Should().Be("SKU-DAI-FAN-693");
        draft.Lines[0].RecommendedAction.Should().Be("AddStock");
        draft.Lines[1].ExistsInCatalog.Should().BeFalse();
        draft.Lines[1].RecommendedAction.Should().Be("CreateProduct");
    }

    [Fact]
    public async Task PosAi_NigerianPidginPhrasing_And_MessageFeedbackPersistence_WorkCleanly()
    {
        // Part A: Nigerian English / Pidgin offline routing
        var deepTools = Substitute.For<IDeepSystemIntelligenceAiTools>();
        deepTools.InspectProductDeepDetailsAsync("Fanta", Arg.Any<CancellationToken>())
            .Returns(new AiProductDeepProfileDto(
                true, Guid.NewGuid(), "fanta", "SKU-DAI-FAN-693", "Dairy & Beverages", null, null, true, 450m, 400m, null, null, 7.5m,
                50000, 50000, 22500000m, 20000000m, ["SKU-DAI-FAN-693"], [], [], [], [], [],
                "Fanta has 50,000 units remaining across Lagos and Ogun stores @ ₦450.00."));
        deepTools.GetStaffPerformanceLeaderboardAsync(30, null, Arg.Any<CancellationToken>())
            .Returns(new AiStaffLeaderboardReportDto(30, null, "Chidinma Okafor", 125000m, 170000m, 12, [], "Top seller is Chidinma Okafor (₦125,000.00)."));

        var providerMgr = Substitute.For<IAiProviderManager>();
        providerMgr.HasAnyLiveProviderConfigured().Returns(false);
        var ctx = Substitute.For<ITenantContext>();
        ctx.SystemRole.Returns("TenantAdmin");

        var orchestrator = new PosCopilotOrchestrator(
            [], Substitute.For<IGiftCardAiTools>(), Substitute.For<IOnboardingAiTools>(),
            Substitute.For<ICatalogInventoryAiTools>(), Substitute.For<IAnalyticsAndOperationsAiTools>(),
            Substitute.For<ITenantAndDirectoryAiTools>(), ctx, Substitute.For<IChatClient>(), providerMgr,
            deepTools: deepTools);

        var pidgin1 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("how many Fanta remain for Lagos shop?", PreferredProvider: "Offline"));
        var pidgin2 = await orchestrator.ProcessPromptAsync(new CopilotChatRequestDto("who sell pass this week?", PreferredProvider: "Offline"));

        pidgin1.ExecutedTools.Should().Contain("DeepSystemIntelligenceAiTools.InspectProductDeepDetails");
        pidgin2.ExecutedTools.Should().Contain("DeepSystemIntelligenceAiTools.GetStaffPerformanceLeaderboard");

        // Part B: Thumbs Up / Down feedback persistence scoped to signed-in user
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var sessions = new List<AiChatSession>();
        var messages = new List<AiChatMessage>();

        var sRepo = Substitute.For<IAiChatSessionRepository>();
        sRepo.GetQueryable().Returns(_ => sessions.AsQueryable());
        sRepo.AddAsync(Arg.Any<AiChatSession>()).Returns(ci => { sessions.Add(ci.Arg<AiChatSession>()); return Task.CompletedTask; });

        var mRepo = Substitute.For<IAiChatMessageRepository>();
        mRepo.GetQueryable().Returns(_ => messages.AsQueryable());
        mRepo.AddAsync(Arg.Any<AiChatMessage>()).Returns(ci =>
        {
            var m = ci.Arg<AiChatMessage>();
            var parent = sessions.First(s => s.Id == m.SessionId);
            m.Session = parent;
            parent.Messages.Add(m);
            messages.Add(m);
            return Task.CompletedTask;
        });

        var uCtx = Substitute.For<ITenantContext>();
        uCtx.UserId.Returns(userId);
        var oCtx = Substitute.For<ITenantContext>();
        oCtx.UserId.Returns(otherUserId);

        var svcUser = new AiChatHistoryService(sRepo, mRepo, uCtx, Substitute.For<IUnitOfWork>());
        var svcOther = new AiChatHistoryService(sRepo, mRepo, oCtx, Substitute.For<IUnitOfWork>());

        var (sid, mid) = await svcUser.SaveTurnWithIdsAsync(null, null, "Check Fanta", new CopilotChatResponseDto("Check Fanta", "50,000 left", "Gemini Live", [], [], DateTimeOffset.UtcNow));
        sid.Should().NotBeNull();
        mid.Should().NotBeNull();

        (await svcOther.SetMessageFeedbackAsync(mid!.Value, new AiMessageFeedbackRequestDto(-1))).Should().BeFalse();
        (await svcUser.SetMessageFeedbackAsync(mid.Value, new AiMessageFeedbackRequestDto(1, "Spot on"))).Should().BeTrue();

        var detail = await svcUser.GetSessionDetailAsync(sid!.Value);
        detail!.Messages.First(m => m.Id == mid.Value).FeedbackRating.Should().Be(1);
        detail.Messages.First(m => m.Id == mid.Value).FeedbackNote.Should().Be("Spot on");
    }
}
