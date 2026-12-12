using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MediatR;
using NSubstitute;
using POS.AI.Agents.Tools;
using POS.AI.History;
using POS.AI.Models;
using POS.Application.Commands.Customer.Create;
using POS.Application.Commands.InventoryOrder.Create;
using POS.Application.Commands.Staff.Create;
using POS.Application.Commands.StockRequisition.Create;
using POS.Application.Commands.Tenant.Create;
using POS.Application.Commands.Tenant.SetStatus;
using POS.Application.DTOs;
using POS.Application.DTOs.InventoryOrder;
using POS.Application.DTOs.StockRequisition;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.AI;

public class PosAiEnterpriseToolsTests
{
    private static PeopleAndOrgAiTools BuildPeopleTools(
        bool isSuperAdmin,
        IMediator? mediator = null,
        IEnumerable<Store>? stores = null,
        IEnumerable<Customer>? customers = null,
        IEnumerable<Tenant>? tenants = null)
    {
        var med = mediator ?? Substitute.For<IMediator>();
        var custRepo = Substitute.For<ICustomerRepository>();
        var staffRepo = Substitute.For<IStaffRepository>();
        var roleRepo = Substitute.For<IRoleRepository>();
        var storeRepo = Substitute.For<IStoreRepository>();
        var tenantRepo = Substitute.For<ITenantRepository>();
        var subRepo = Substitute.For<ITenantSubscriptionRepository>();
        var txRepo = Substitute.For<ITransactionRepository>();
        var ctx = Substitute.For<ITenantContext>();
        var uow = Substitute.For<IUnitOfWork>();

        ctx.IsSuperAdmin.Returns(isSuperAdmin);
        if (!isSuperAdmin) ctx.TenantId.Returns(Guid.NewGuid());

        custRepo.GetQueryable().Returns((customers ?? Enumerable.Empty<Customer>()).AsQueryable());
        staffRepo.GetQueryable().Returns(Enumerable.Empty<Staff>().AsQueryable());
        roleRepo.GetQueryable().Returns(Enumerable.Empty<Role>().AsQueryable());
        storeRepo.GetQueryable().Returns((stores ?? Enumerable.Empty<Store>()).AsQueryable());
        tenantRepo.GetQueryable().Returns((tenants ?? Enumerable.Empty<Tenant>()).AsQueryable());
        txRepo.GetQueryable().Returns(Enumerable.Empty<Transaction>().AsQueryable());

        return new PeopleAndOrgAiTools(med, custRepo, staffRepo, roleRepo, storeRepo, tenantRepo, subRepo, txRepo, ctx, uow);
    }

    [Fact]
    public async Task PosAi_CreateCustomer_SlotFillsMissingInfo_ThenCreatesWithLoyaltyCardNo()
    {
        // Arrange
        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>())
            .Returns(new CustomerDto
            {
                Id = Guid.NewGuid(),
                FirstName = "Ada",
                LastName = "Okafor",
                Phone = "08031234567",
                Email = "ada@mail.com",
                LoyaltyCardNo = "RLT-LOY-882910"
            });

        var tools = BuildPeopleTools(isSuperAdmin: false, mediator: mediator);

        // Act 1: User says "create a new customer" with no details
        var ask = await tools.InteractiveCreateCustomerAsync(new AiCreateCustomerRequestDto());

        // Act 2: User submits details with CommitNow = true
        var created = await tools.InteractiveCreateCustomerAsync(new AiCreateCustomerRequestDto(
            FirstName: "Ada", LastName: "Okafor", Phone: "08031234567", Email: "ada@mail.com", CommitNow: true));

        // Assert
        ask.IsComplete.Should().BeFalse();
        ask.MissingFields.Should().Contain("First Name");
        ask.MissingFields.Should().Contain("Phone Number or Email");

        created.WasCreated.Should().BeTrue();
        created.LoyaltyCardNo.Should().Be("RLT-LOY-882910");
        created.PromptQuestionOrSummary.Should().Contain("Ada Okafor");
    }

    [Fact]
    public async Task PosAi_CreateStaff_ResolvesStoreManagerAndAvailableStore_AndReturnsOneTimeTempPasswordAndPin()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var stores = new[]
        {
            new Store { Id = storeId, TenantId = tenantId, Code = "LAG-01", Name = "lagos airealtage mall", Address = "Plot 1", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true }
        };

        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<CreateStaffCommand>(), Arg.Any<CancellationToken>())
            .Returns(new StaffDto
            {
                Id = Guid.NewGuid(),
                FirstName = "Tunde",
                LastName = "Bakare",
                Email = "tunde@airealtage.com",
                EmployeeNo = "EMP-2612-101",
                SystemRole = SystemRole.StoreManager,
                StoreId = storeId,
                GeneratedPassword = "Tmp#92Kx!4",
                GeneratedPin = "4829"
            });

        var tools = BuildPeopleTools(isSuperAdmin: false, mediator: mediator, stores: stores);

        // Act 1: Mirrors user screenshot ("create a new staff and give it the role of a store manager and assign it to the store available")
        var step1 = await tools.InteractiveCreateStaffAsync(new AiCreateStaffRequestDto(RoleName: "store manager"));

        // Act 2: User confirms form with name & email
        var step2 = await tools.InteractiveCreateStaffAsync(new AiCreateStaffRequestDto(
            FirstName: "Tunde", LastName: "Bakare", Email: "tunde@airealtage.com",
            RoleName: "store manager", StoreName: "lagos airealtage mall", CommitNow: true));

        // Assert 1: Automatically resolved StoreManager + the 1 available store, and asks for missing Name & Email
        step1.IsComplete.Should().BeFalse();
        step1.ResolvedSystemRole.Should().Be("StoreManager");
        step1.ResolvedStoreName.Should().Be("lagos airealtage mall");
        step1.MissingFields.Should().Contain(["First Name", "Last Name", "Email Address"]);

        // Assert 2: Returns auto-generated one-time temp password and 4-digit POS PIN
        step2.WasCreated.Should().BeTrue();
        step2.GeneratedPassword.Should().Be("Tmp#92Kx!4");
        step2.GeneratedPin.Should().Be("4829");
    }

    [Fact]
    public async Task PosAi_SuperAdmin_CanCreateAndSuspendTenants_ButCannotCreateCustomersOrStaff()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var tenants = new[]
        {
            new Tenant { Id = tenantId, BusinessName = "Chidan smart store", Slug = "chi_smt_str", ContactEmail = "chidan@gmail.com", Country = "Nigeria", IsActive = true }
        };

        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<CreateTenantCommand>(), Arg.Any<CancellationToken>())
            .Returns(new TenantDto
            {
                Id = Guid.NewGuid(),
                BusinessName = "Metro Supermart",
                Slug = "metro-supermart",
                ContactEmail = "info@metro.com",
                OwnerEmail = "owner@metro.com",
                GeneratedPassword = "Own#77Pq!2"
            });

        var superAdminTools = BuildPeopleTools(isSuperAdmin: true, mediator: mediator, tenants: tenants);
        var tenantAdminTools = BuildPeopleTools(isSuperAdmin: false, mediator: mediator, tenants: tenants);

        // Act & Assert 1: SuperAdmin CAN onboard a Tenant and suspend an existing Tenant
        var createdTenant = await superAdminTools.InteractiveCreateTenantAsync(new AiCreateTenantRequestDto(
            BusinessName: "Metro Supermart", ContactEmail: "info@metro.com",
            AdminFirstName: "Chidi", AdminLastName: "Okeke", AdminEmail: "owner@metro.com",
            Plan: "Pro", CommitNow: true));
        createdTenant.WasCreated.Should().BeTrue();
        createdTenant.GeneratedAdminPassword.Should().Be("Own#77Pq!2");

        var suspended = await superAdminTools.ExecuteTenantLifecycleAsync(
            new AiTenantLifecycleRequestDto("Chidan smart store", "Suspend", CommitNow: true));
        suspended.Executed.Should().BeTrue();
        await mediator.Received(1).Send(Arg.Is<SetTenantStatusCommand>(c => c.Id == tenantId && c.IsActive == false), Arg.Any<CancellationToken>());

        // Act & Assert 2: SuperAdmin CANNOT create Tenant Customers or Tenant Staff
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            superAdminTools.InteractiveCreateCustomerAsync(new AiCreateCustomerRequestDto("Ada", "Okafor", "0803", CommitNow: true)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            superAdminTools.InteractiveCreateStaffAsync(new AiCreateStaffRequestDto("Tunde", "Bakare", "t@x.com", "Cashier", CommitNow: true)));

        // Act & Assert 3: TenantAdmin CANNOT create or suspend Tenants
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            tenantAdminTools.InteractiveCreateTenantAsync(new AiCreateTenantRequestDto("Hack Corp", ContactEmail: "a@b.com", AdminFirstName: "A", AdminLastName: "B", CommitNow: true)));
    }

    [Fact]
    public void PosAi_FinancialSafety_TransactionsAndTillSessionsExposeOnlyReadOnlyTools_AndNoPurgeToolsExist()
    {
        // Arrange
        var opsTools = new OperationsAndIntelligenceAiTools(
            Substitute.For<IMediator>(),
            Substitute.For<ITerminalRepository>(),
            Substitute.For<IStoreRepository>(),
            Substitute.For<ITransactionRepository>(),
            Substitute.For<ITillSessionRepository>(),
            Substitute.For<IAuditLogRepository>(),
            Substitute.For<ITenantContext>());

        var peopleTools = BuildPeopleTools(isSuperAdmin: false);

        // Act
        var allFunctionNames = opsTools.GetAiFunctions()
            .Concat(peopleTools.GetAiFunctions())
            .Select(f => f.Name)
            .ToList();

        // Assert: Transactions & Till Sessions are strictly Read-Only, and NO permanent Purge tool exists
        allFunctionNames.Should().Contain("SearchTransactionsReadOnly");
        allFunctionNames.Should().Contain("ListTillSessionsReadOnly");
        allFunctionNames.Should().NotContain(n => n.Contains("CreateTransaction", StringComparison.OrdinalIgnoreCase));
        allFunctionNames.Should().NotContain(n => n.Contains("DeleteTransaction", StringComparison.OrdinalIgnoreCase));
        allFunctionNames.Should().NotContain(n => n.Contains("OpenTill", StringComparison.OrdinalIgnoreCase));
        allFunctionNames.Should().NotContain(n => n.Contains("CloseTill", StringComparison.OrdinalIgnoreCase));
        allFunctionNames.Should().NotContain(n => n.Contains("Purge", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PosAi_CreateInventoryOrder_ResolvesStoreAndFanta_AsksForQuantity_ThenCreatesMovementOrder()
    {
        // Arrange (mirrors user screenshot: lagos airealtage mall + fanta SKU-DAI-FAN-693)
        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var stores = new[]
        {
            new Store { Id = storeId, TenantId = tenantId, Code = "LAGAIR", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true }
        };
        var product = new Product { Id = productId, TenantId = tenantId, Name = "fanta", MasterSku = "SKU-DAI-FAN-693", IsActive = true };
        var variants = new[]
        {
            new ProductVariant { Id = variantId, TenantId = tenantId, ProductId = productId, Product = product, Sku = "SKU-DAI-FAN-693", Barcode = "SKU-DAI-FAN-693", BasePrice = 4500m, IsActive = true }
        };

        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<CreateInventoryOrderCommand>(), Arg.Any<CancellationToken>())
            .Returns(new InventoryOrderDto
            {
                Id = Guid.NewGuid(),
                OrderNumber = "INV-20261211-FANTA01",
                DestinationStoreId = storeId,
                Type = InventoryOrderType.HqToStore,
                Status = InventoryOrderStatus.Draft
            });

        var storeRepo = Substitute.For<IStoreRepository>();
        storeRepo.GetQueryable().Returns(stores.AsQueryable());
        var variantRepo = Substitute.For<IProductVariantRepository>();
        variantRepo.GetQueryable().Returns(variants.AsQueryable());
        var ctx = Substitute.For<ITenantContext>();
        ctx.IsSuperAdmin.Returns(false);
        ctx.TenantId.Returns(tenantId);

        var tools = new MarketingAndSupplyChainAiTools(
            mediator,
            Substitute.For<IProductRepository>(),
            variantRepo,
            Substitute.For<ICategoryRepository>(),
            storeRepo,
            Substitute.For<IPromotionRepository>(),
            Substitute.For<ICouponRepository>(),
            Substitute.For<ILoyaltyLedgerRepository>(),
            Substitute.For<IStockRequisitionRepository>(),
            Substitute.For<IInventoryOrderRepository>(),
            Substitute.For<IGiftCardRepository>(),
            Substitute.For<ICustomerRepository>(),
            ctx,
            Substitute.For<IUnitOfWork>());

        // Act 1: User asks to create move order without quantity
        var step1 = await tools.InteractiveCreateInventoryOrderAsync(new AiCreateInventoryOrderRequestDto(
            DestinationStoreName: "lagos airealtage mall",
            ProductNameOrSku: "fanta"));

        // Act 2: User enters quantity = 50 in inline form and clicks Confirm
        var step2 = await tools.InteractiveCreateInventoryOrderAsync(new AiCreateInventoryOrderRequestDto(
            TransferType: "HqToStore",
            DestinationStoreName: "lagos airealtage mall",
            ProductNameOrSku: "fanta (SKU-DAI-FAN-693)",
            Quantity: 50,
            CommitNow: true));

        // Assert 1: Resolves both store & Fanta SKU, asks only for Quantity, and supplies dropdown options
        step1.IsComplete.Should().BeFalse();
        step1.DestinationStoreName.Should().Be("lagos airealtage mall");
        step1.ProductSku.Should().Be("SKU-DAI-FAN-693");
        step1.MissingFields.Should().Contain("Quantity (units)");
        step1.AvailableStores.Should().Contain("lagos airealtage mall");
        step1.AvailableProducts.Should().Contain("fanta (SKU-DAI-FAN-693)");

        // Assert 2: Creates Movement Order via MediatR
        step2.WasCreated.Should().BeTrue();
        step2.OrderNumber.Should().Be("INV-20261211-FANTA01");
        step2.PromptQuestionOrSummary.Should().Contain("50 unit(s)");
    }

    [Fact]
    public async Task PosAi_CreateStockRequisition_ResolvesStoreAndProduct_ThenCreatesRequisition()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var stores = new[]
        {
            new Store { Id = storeId, TenantId = tenantId, Code = "LAGAIR", Name = "lagos airealtage mall", Address = "Ikeja", City = "Lagos", Country = "Nigeria", Timezone = "Africa/Lagos", IsActive = true }
        };
        var product = new Product { Id = productId, TenantId = tenantId, Name = "fanta", MasterSku = "SKU-DAI-FAN-693", IsActive = true };
        var variants = new[]
        {
            new ProductVariant { Id = variantId, TenantId = tenantId, ProductId = productId, Product = product, Sku = "SKU-DAI-FAN-693", Barcode = "SKU-DAI-FAN-693", BasePrice = 4500m, IsActive = true }
        };

        var mediator = Substitute.For<IMediator>();
        mediator.Send(Arg.Any<CreateStockRequisitionCommand>(), Arg.Any<CancellationToken>())
            .Returns(new StockRequisitionDto
            {
                Id = Guid.NewGuid(),
                RequisitionNumber = "REQ-20261211-FANTA01",
                RequestingStoreId = storeId,
                Status = RequisitionStatus.Pending
            });

        var storeRepo = Substitute.For<IStoreRepository>();
        storeRepo.GetQueryable().Returns(stores.AsQueryable());
        var variantRepo = Substitute.For<IProductVariantRepository>();
        variantRepo.GetQueryable().Returns(variants.AsQueryable());
        var ctx = Substitute.For<ITenantContext>();
        ctx.IsSuperAdmin.Returns(false);
        ctx.TenantId.Returns(tenantId);

        var tools = new MarketingAndSupplyChainAiTools(
            mediator,
            Substitute.For<IProductRepository>(),
            variantRepo,
            Substitute.For<ICategoryRepository>(),
            storeRepo,
            Substitute.For<IPromotionRepository>(),
            Substitute.For<ICouponRepository>(),
            Substitute.For<ILoyaltyLedgerRepository>(),
            Substitute.For<IStockRequisitionRepository>(),
            Substitute.For<IInventoryOrderRepository>(),
            Substitute.For<IGiftCardRepository>(),
            Substitute.For<ICustomerRepository>(),
            ctx,
            Substitute.For<IUnitOfWork>());

        // Act
        var created = await tools.InteractiveCreateStockRequisitionAsync(new AiCreateStockRequisitionRequestDto(
            RequestingStoreName: "lagos airealtage mall",
            ProductNameOrSku: "fanta",
            Quantity: 100,
            CommitNow: true));

        // Assert
        created.WasCreated.Should().BeTrue();
        created.RequisitionNumber.Should().Be("REQ-20261211-FANTA01");
        created.PromptQuestionOrSummary.Should().Contain("100 unit(s)");
    }

    [Fact]
    public async Task PosAi_ChatHistory_CreatesSessionAndSyncsAcrossDevicesForSameManager()
    {
        // Arrange: Shared PostgreSQL store simulated across two logins (Work PC + Home Laptop)
        var tenantId = Guid.NewGuid();
        var storeId = Guid.NewGuid();
        var managerUserId = Guid.NewGuid();

        var sessionsStore = new List<AiChatSession>();
        var sessionRepo = Substitute.For<IAiChatSessionRepository>();
        sessionRepo.GetQueryable().Returns(_ => sessionsStore.AsQueryable());
        sessionRepo.AddAsync(Arg.Any<AiChatSession>()).Returns(ci =>
        {
            sessionsStore.Add(ci.Arg<AiChatSession>());
            return Task.CompletedTask;
        });

        var msgRepo = Substitute.For<IAiChatMessageRepository>();
        msgRepo.AddAsync(Arg.Any<AiChatMessage>()).Returns(ci =>
        {
            var m = ci.Arg<AiChatMessage>();
            var parent = sessionsStore.First(s => s.Id == m.SessionId);
            parent.Messages.Add(m);
            return Task.CompletedTask;
        });

        var uow = Substitute.For<IUnitOfWork>();

        // Login 1 (Work PC)
        var workCtx = Substitute.For<ITenantContext>();
        workCtx.UserId.Returns(managerUserId);
        workCtx.TenantId.Returns(tenantId);
        workCtx.StoreId.Returns(storeId);
        workCtx.IsSuperAdmin.Returns(false);

        var workHistoryService = new AiChatHistoryService(sessionRepo, msgRepo, workCtx, uow);

        var turn1Response = new CopilotChatResponseDto(
            Prompt: "Track movement order INV-20261212-001",
            Reply: "Order INV-20261212-001 is InTransit with 50 units of Fanta.",
            ProviderUsed: "Gemini (gemini-3.5-flash-lite) Live",
            ExecutedTools: ["MarketingAndSupplyChainAiTools.ListInventoryOrders"],
            ActionCards: [new CopilotActionCardDto("InventoryOrderList", "Movement Orders", "1 order", "Live DB", "Info", "Open", "/app/inventory/orders", new { count = 1 })],
            Timestamp: DateTimeOffset.UtcNow);

        var sessionId = await workHistoryService.SaveTurnAsync(null, storeId, turn1Response.Prompt, turn1Response);
        sessionId.Should().NotBeNull();

        var turn2Response = new CopilotChatResponseDto(
            Prompt: "Mark it received when it arrives",
            Reply: "Prepared confirmation card to mark INV-20261212-001 as Received.",
            ProviderUsed: "Gemini (gemini-3.5-flash-lite) Live",
            ExecutedTools: ["MarketingAndSupplyChainAiTools.ManageInventoryOrder"],
            ActionCards: [],
            Timestamp: DateTimeOffset.UtcNow);

        var sameSessionId = await workHistoryService.SaveTurnAsync(sessionId, storeId, turn2Response.Prompt, turn2Response);
        sameSessionId.Should().Be(sessionId);

        var appended = await workHistoryService.AppendMessageAsync(sessionId!.Value, new AppendAiChatMessageRequestDto(
            Role: "assistant",
            Text: "Order INV-20261212-001 marked as Received!",
            Provider: "RetailOS AI Agent • Live DB",
            Tools: ["MarketingAndSupplyChainAiTools.ManageInventoryOrder"]));
        appended.Should().BeTrue();

        // Act: Login 2 (Home Laptop, fresh service instance, same manager account)
        var homeCtx = Substitute.For<ITenantContext>();
        homeCtx.UserId.Returns(managerUserId);
        homeCtx.TenantId.Returns(tenantId);
        homeCtx.IsSuperAdmin.Returns(false);

        var homeHistoryService = new AiChatHistoryService(sessionRepo, msgRepo, homeCtx, uow);
        var syncedSessions = await homeHistoryService.ListSessionsAsync();
        var syncedDetail = await homeHistoryService.GetSessionDetailAsync(sessionId.Value);

        // Assert: Exact conversation & inline confirmation synced to the manager's account
        syncedSessions.Should().HaveCount(1);
        syncedSessions[0].Title.Should().Contain("Track movement order INV-20261212-001");
        syncedSessions[0].MessageCount.Should().Be(5);

        syncedDetail.Should().NotBeNull();
        syncedDetail!.Messages.Should().HaveCount(5);
        syncedDetail.Messages[0].Role.Should().Be("user");
        syncedDetail.Messages[1].Tools.Should().Contain("MarketingAndSupplyChainAiTools.ListInventoryOrders");
        syncedDetail.Messages[1].ActionCards.Should().HaveCount(1);
        syncedDetail.Messages[4].Text.Should().Contain("marked as Received");
    }

    [Fact]
    public async Task PosAi_ChatHistory_EnforcesStrictUserPrivacyAndSoftArchive()
    {
        // Arrange: Two different staff users in the SAME company/tenant
        var tenantId = Guid.NewGuid();
        var managerAId = Guid.NewGuid();
        var managerBId = Guid.NewGuid();

        var sessionsStore = new List<AiChatSession>();
        var sessionRepo = Substitute.For<IAiChatSessionRepository>();
        sessionRepo.GetQueryable().Returns(_ => sessionsStore.AsQueryable());
        sessionRepo.AddAsync(Arg.Any<AiChatSession>()).Returns(ci =>
        {
            sessionsStore.Add(ci.Arg<AiChatSession>());
            return Task.CompletedTask;
        });

        var msgRepo = Substitute.For<IAiChatMessageRepository>();
        msgRepo.AddAsync(Arg.Any<AiChatMessage>()).Returns(ci =>
        {
            var m = ci.Arg<AiChatMessage>();
            var parent = sessionsStore.First(s => s.Id == m.SessionId);
            parent.Messages.Add(m);
            return Task.CompletedTask;
        });

        var uow = Substitute.For<IUnitOfWork>();

        var ctxA = Substitute.For<ITenantContext>();
        ctxA.UserId.Returns(managerAId);
        ctxA.TenantId.Returns(tenantId);
        ctxA.IsSuperAdmin.Returns(false);

        var ctxB = Substitute.For<ITenantContext>();
        ctxB.UserId.Returns(managerBId);
        ctxB.TenantId.Returns(tenantId);
        ctxB.IsSuperAdmin.Returns(false);

        var serviceA = new AiChatHistoryService(sessionRepo, msgRepo, ctxA, uow);
        var serviceB = new AiChatHistoryService(sessionRepo, msgRepo, ctxB, uow);

        var resp = new CopilotChatResponseDto("Private stock audit", "Audit complete.", "Gemini Live", [], [], DateTimeOffset.UtcNow);
        var sessionId = await serviceA.SaveTurnAsync(null, null, resp.Prompt, resp);
        sessionId.Should().NotBeNull();

        // Act: Manager B tries to list, inspect, append to, or archive Manager A's session
        var bSessions = await serviceB.ListSessionsAsync();
        var bDetail = await serviceB.GetSessionDetailAsync(sessionId!.Value);
        var bAppend = await serviceB.AppendMessageAsync(sessionId.Value, new AppendAiChatMessageRequestDto("user", "snooping"));
        var bArchive = await serviceB.ArchiveSessionAsync(sessionId.Value);

        // Assert: Zero cross-user visibility or modification
        bSessions.Should().BeEmpty();
        bDetail.Should().BeNull();
        bAppend.Should().BeFalse();
        bArchive.Should().BeFalse();

        // Act: Manager A soft-archives their own session
        var aArchive = await serviceA.ArchiveSessionAsync(sessionId.Value);
        var aSessionsAfter = await serviceA.ListSessionsAsync();
        var aDetailAfter = await serviceA.GetSessionDetailAsync(sessionId.Value);

        // Assert: Soft-archived (row retained with IsArchived = true, hidden from active lists)
        aArchive.Should().BeTrue();
        sessionsStore.Should().HaveCount(1);
        sessionsStore[0].IsArchived.Should().BeTrue();
        aSessionsAfter.Should().BeEmpty();
        aDetailAfter.Should().BeNull();
    }

    [Fact]
    public async Task PosAi_ChatHistory_ClearAllArchivesOnlyCurrentUsersSessions()
    {
        // Arrange: Manager A has 2 chats, Manager B has 1 chat in the same tenant
        var tenantId = Guid.NewGuid();
        var managerAId = Guid.NewGuid();
        var managerBId = Guid.NewGuid();

        var sessionsStore = new List<AiChatSession>();
        var sessionRepo = Substitute.For<IAiChatSessionRepository>();
        sessionRepo.GetQueryable().Returns(_ => sessionsStore.AsQueryable());
        sessionRepo.AddAsync(Arg.Any<AiChatSession>()).Returns(ci =>
        {
            sessionsStore.Add(ci.Arg<AiChatSession>());
            return Task.CompletedTask;
        });

        var msgRepo = Substitute.For<IAiChatMessageRepository>();
        msgRepo.AddAsync(Arg.Any<AiChatMessage>()).Returns(ci =>
        {
            var m = ci.Arg<AiChatMessage>();
            sessionsStore.First(s => s.Id == m.SessionId).Messages.Add(m);
            return Task.CompletedTask;
        });

        var uow = Substitute.For<IUnitOfWork>();

        var ctxA = Substitute.For<ITenantContext>();
        ctxA.UserId.Returns(managerAId);
        ctxA.TenantId.Returns(tenantId);
        ctxA.IsSuperAdmin.Returns(false);

        var ctxB = Substitute.For<ITenantContext>();
        ctxB.UserId.Returns(managerBId);
        ctxB.TenantId.Returns(tenantId);
        ctxB.IsSuperAdmin.Returns(false);

        var serviceA = new AiChatHistoryService(sessionRepo, msgRepo, ctxA, uow);
        var serviceB = new AiChatHistoryService(sessionRepo, msgRepo, ctxB, uow);

        var dummyReply = new CopilotChatResponseDto("q", "a", "Gemini Live", [], [], DateTimeOffset.UtcNow);
        await serviceA.SaveTurnAsync(null, null, "Check Lagos stock", dummyReply);
        await serviceA.SaveTurnAsync(null, null, "Track movement order #1", dummyReply);
        await serviceB.SaveTurnAsync(null, null, "Manager B shift notes", dummyReply);

        // Act: Manager A clicks "Clear All History"
        var clearedCount = await serviceA.ArchiveAllSessionsAsync();

        // Assert: Only Manager A's 2 chats are archived; Manager B's chat stays active
        clearedCount.Should().Be(2);
        (await serviceA.ListSessionsAsync()).Should().BeEmpty();
        var bRemaining = await serviceB.ListSessionsAsync();
        bRemaining.Should().HaveCount(1);
        bRemaining[0].Title.Should().Contain("Manager B shift notes");
    }
}
