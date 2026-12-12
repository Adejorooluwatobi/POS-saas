using System;
using System.Collections.Generic;
using System.Text.Json;
using AutoMapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using POS.Application;
using POS.Application.DTOs;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using Xunit;

namespace POS.Test.Application;

public class ProductMappingTests
{
    private readonly IMapper _mapper;

    public ProductMappingTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationServices();
        services.AddSingleton(Substitute.For<IEncryptionService>());
        var sp = services.BuildServiceProvider();

        _mapper = sp.GetRequiredService<IMapper>();
    }

    [Fact]
    public void ProductToProductDto_WithBranchInventory_MapsLiveStockAndStoreStocks()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var storeAId = Guid.NewGuid();
        var storeBId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var storeA = new Store
        {
            Id = storeAId,
            TenantId = tenantId,
            Code = "LAGAIR",
            Name = "lagos airealtage mall",
            Address = "Airport Road",
            City = "Lagos",
            Country = "Nigeria",
            Timezone = "Africa/Lagos"
        };

        var storeB = new Store
        {
            Id = storeBId,
            TenantId = tenantId,
            Code = "ABJ01",
            Name = "Abuja Central",
            Address = "Wuse II",
            City = "Abuja",
            Country = "Nigeria",
            Timezone = "Africa/Lagos"
        };

        var product = new Product
        {
            Id = productId,
            TenantId = tenantId,
            MasterSku = "SKU-DAI-FAN-693",
            Name = "fanta",
            Variants = new List<ProductVariant>
            {
                new()
                {
                    Id = variantId,
                    TenantId = tenantId,
                    ProductId = productId,
                    Sku = "SKU-DAI-FAN-693",
                    Barcode = "SKU-DAI-FAN-693",
                    BasePrice = 450m,
                    CostPrice = 400m,
                    LowStockThreshold = 15,
                    Attributes = JsonDocument.Parse("{}"),
                    Inventories = new List<Inventory>
                    {
                        new()
                        {
                            TenantId = tenantId,
                            VariantId = variantId,
                            StoreId = storeAId,
                            Store = storeA,
                            QuantityOnHand = 50000,
                            QuantityReserved = 0,
                            ReorderPoint = 0
                        },
                        new()
                        {
                            TenantId = tenantId,
                            VariantId = variantId,
                            StoreId = storeBId,
                            Store = storeB,
                            QuantityOnHand = 2500,
                            QuantityReserved = 50,
                            ReorderPoint = 20
                        }
                    }
                }
            }
        };

        // Act
        var dto = _mapper.Map<ProductDto>(product);

        // Assert
        dto.StockLevel.Should().Be(52500);
        dto.QuantityReserved.Should().Be(50);
        dto.QuantityAvailable.Should().Be(52450);
        dto.LowStockThreshold.Should().Be(20);
        dto.StoreStocks.Should().HaveCount(2);

        dto.StoreStocks.Should().ContainSingle(s =>
            s.StoreId == storeAId &&
            s.StoreName == "lagos airealtage mall" &&
            s.StoreCode == "LAGAIR" &&
            s.QuantityOnHand == 50000 &&
            s.QuantityAvailable == 50000);

        dto.StoreStocks.Should().ContainSingle(s =>
            s.StoreId == storeBId &&
            s.StoreName == "Abuja Central" &&
            s.QuantityOnHand == 2500 &&
            s.QuantityReserved == 50 &&
            s.QuantityAvailable == 2450);
    }

    [Fact]
    public void ProductToProductDto_WithoutInventory_DefaultsStockToZero()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var productId = Guid.NewGuid();

        var product = new Product
        {
            Id = productId,
            TenantId = tenantId,
            MasterSku = "SKU-EMPTY-001",
            Name = "Unseeded Item",
            Variants = new List<ProductVariant>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    ProductId = productId,
                    Sku = "SKU-EMPTY-001",
                    Barcode = "SKU-EMPTY-001",
                    BasePrice = 100m,
                    LowStockThreshold = 10,
                    Attributes = JsonDocument.Parse("{}")
                }
            }
        };

        // Act
        var dto = _mapper.Map<ProductDto>(product);

        // Assert
        dto.StockLevel.Should().Be(0);
        dto.QuantityReserved.Should().Be(0);
        dto.QuantityAvailable.Should().Be(0);
        dto.LowStockThreshold.Should().Be(10);
        dto.StoreStocks.Should().BeEmpty();
    }
}
