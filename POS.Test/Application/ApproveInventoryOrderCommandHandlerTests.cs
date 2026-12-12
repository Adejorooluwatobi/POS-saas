using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using POS.Application.Commands.InventoryOrder.Approve;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.Application;

public class ApproveInventoryOrderCommandHandlerTests
{
    private readonly IInventoryOrderRepository _orderRepo = Substitute.For<IInventoryOrderRepository>();
    private readonly IInventoryRepository _inventoryRepo = Substitute.For<IInventoryRepository>();
    private readonly IProductVariantRepository _variantRepo = Substitute.For<IProductVariantRepository>();
    private readonly IStockRequisitionRepository _requisitionRepo = Substitute.For<IStockRequisitionRepository>();
    private readonly IStockMovementRepository _movementRepo = Substitute.For<IStockMovementRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ITenantContext _tenantContext = Substitute.For<ITenantContext>();

    private readonly ApproveInventoryOrderCommandHandler _handler;

    public ApproveInventoryOrderCommandHandlerTests()
    {
        _handler = new ApproveInventoryOrderCommandHandler(
            _orderRepo,
            _inventoryRepo,
            _variantRepo,
            _requisitionRepo,
            _movementRepo,
            _uow,
            _tenantContext);
    }

    [Fact]
    public async Task Handle_CrossStoreTransferWithPreloadedVariant_CreatesDestinationInventoryAndApproves()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var sourceStoreId = Guid.NewGuid();
        var destStoreId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        _tenantContext.TenantId.Returns(tenantId);
        _tenantContext.StoreId.Returns(destStoreId);
        _tenantContext.UserId.Returns(managerId);
        _tenantContext.SystemRole.Returns("StoreManager");

        var variant = new ProductVariant
        {
            Id = variantId,
            TenantId = tenantId,
            ProductId = productId,
            Sku = "SKU-DAI-FAN-693",
            Barcode = "SKU-DAI-FAN-693",
            BasePrice = 450m,
            IsBaseUnit = true,
            ConversionFactor = 1m,
            Attributes = JsonDocument.Parse("{}")
        };

        var order = new InventoryOrder
        {
            Id = orderId,
            TenantId = tenantId,
            OrderNumber = "INV-20261212-20F40BFC",
            Type = InventoryOrderType.StoreToStore,
            Status = InventoryOrderStatus.Received,
            SourceStoreId = sourceStoreId,
            DestinationStoreId = destStoreId,
            CreatedByStaffId = Guid.NewGuid(),
            Items = new List<InventoryOrderItem>
            {
                new()
                {
                    InventoryOrderId = orderId,
                    VariantId = variantId,
                    Variant = variant,
                    QuantityOrdered = 1000,
                    QuantityReceived = 1000,
                    QuantityReceivedBaseUnits = 1000
                }
            }
        };

        _orderRepo.GetByIdAsync(orderId).Returns(order);
        _inventoryRepo.GetByVariantAndStoreAsync(variantId, destStoreId).Returns((Inventory?)null);

        Inventory? addedInventory = null;
        await _inventoryRepo.AddAsync(Arg.Do<Inventory>(inv => addedInventory = inv));

        // Act
        await _handler.Handle(new ApproveInventoryOrderCommand(orderId), CancellationToken.None);

        // Assert
        order.Status.Should().Be(InventoryOrderStatus.Approved);
        order.ApprovedByStaffId.Should().Be(managerId);

        addedInventory.Should().NotBeNull();
        addedInventory!.TenantId.Should().Be(tenantId);
        addedInventory.StoreId.Should().Be(destStoreId);
        addedInventory.VariantId.Should().Be(variantId);
        addedInventory.QuantityOnHand.Should().Be(1000);

        await _variantRepo.DidNotReceive().GetByIdAsync(Arg.Any<Guid>());
        await _movementRepo.Received(1).AddAsync(Arg.Is<StockMovement>(m =>
            m.StoreId == destStoreId &&
            m.VariantId == variantId &&
            m.QuantityChange == 1000 &&
            m.BalanceAfter == 1000));
        await _uow.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenOrderItemVariantNotPreloaded_FallsBackToVariantRepository()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var destStoreId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        _tenantContext.TenantId.Returns(tenantId);
        _tenantContext.StoreId.Returns(destStoreId);
        _tenantContext.UserId.Returns(Guid.NewGuid());
        _tenantContext.SystemRole.Returns("StoreManager");

        var order = new InventoryOrder
        {
            Id = orderId,
            TenantId = tenantId,
            OrderNumber = "INV-20261212-FALLBACK",
            Type = InventoryOrderType.StoreToStore,
            Status = InventoryOrderStatus.Received,
            DestinationStoreId = destStoreId,
            CreatedByStaffId = Guid.NewGuid(),
            Items = new List<InventoryOrderItem>
            {
                new()
                {
                    InventoryOrderId = orderId,
                    VariantId = variantId,
                    Variant = null!,
                    QuantityOrdered = 50,
                    QuantityReceived = 50,
                    QuantityReceivedBaseUnits = 50
                }
            }
        };

        var fetchedVariant = new ProductVariant
        {
            Id = variantId,
            TenantId = tenantId,
            ProductId = Guid.NewGuid(),
            Sku = "SKU-FALLBACK",
            Barcode = "SKU-FALLBACK",
            BasePrice = 100m,
            IsBaseUnit = true,
            ConversionFactor = 1m,
            Attributes = JsonDocument.Parse("{}")
        };

        _orderRepo.GetByIdAsync(orderId).Returns(order);
        _variantRepo.GetByIdAsync(variantId).Returns(fetchedVariant);
        _inventoryRepo.GetByVariantAndStoreAsync(variantId, destStoreId).Returns((Inventory?)null);

        // Act
        await _handler.Handle(new ApproveInventoryOrderCommand(orderId), CancellationToken.None);

        // Assert
        order.Status.Should().Be(InventoryOrderStatus.Approved);
        await _variantRepo.Received(1).GetByIdAsync(variantId);
        await _inventoryRepo.Received(1).AddAsync(Arg.Is<Inventory>(i =>
            i.StoreId == destStoreId &&
            i.VariantId == variantId &&
            i.QuantityOnHand == 50));
    }
}
