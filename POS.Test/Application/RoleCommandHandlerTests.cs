using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using POS.Application;
using POS.Application.Commands.Role.Create;
using POS.Application.Commands.Role.Update;
using POS.Application.DTOs;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.Application;

public class RoleCommandHandlerTests
{
    private readonly IRoleRepository _roleRepo = Substitute.For<IRoleRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ITenantContext _tenantContext = Substitute.For<ITenantContext>();
    private readonly IMapper _mapper;

    private readonly CreateRoleCommandHandler _createHandler;
    private readonly UpdateRoleCommandHandler _updateHandler;

    public RoleCommandHandlerTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationServices();
        services.AddSingleton(Substitute.For<IEncryptionService>());
        var sp = services.BuildServiceProvider();
        _mapper = sp.GetRequiredService<IMapper>();

        _createHandler = new CreateRoleCommandHandler(_roleRepo, _uow, _mapper, _tenantContext);
        _updateHandler = new UpdateRoleCommandHandler(_roleRepo, _uow, _mapper);
    }

    [Fact]
    public async Task CreateRole_WhenNameUniqueInTenant_CreatesRoleWithTrimmedName()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        _tenantContext.TenantId.Returns(tenantId);
        _roleRepo.ExistsByNameAsync(tenantId, "Cashier", null).Returns(false);

        var dto = new CreateRoleDto
        {
            Name = "  Cashier  ",
            SystemRole = SystemRole.Cashier,
            Description = "Frontline cashier",
            Permissions = new Dictionary<string, bool> { ["VIEW_TRANSACTIONS"] = true }
        };

        Role? added = null;
        await _roleRepo.AddAsync(Arg.Do<Role>(r => added = r));

        // Act
        var result = await _createHandler.Handle(new CreateRoleCommand(dto), CancellationToken.None);

        // Assert
        added.Should().NotBeNull();
        added!.TenantId.Should().Be(tenantId);
        added.Name.Should().Be("Cashier");
        added.SystemRole.Should().Be(SystemRole.Cashier);
        result.Name.Should().Be("Cashier");
        await _uow.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateRole_WhenDuplicateNameExistsInSameTenant_ThrowsInvalidOperationException()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        _tenantContext.TenantId.Returns(tenantId);
        _roleRepo.ExistsByNameAsync(tenantId, "Cashier", null).Returns(true);

        var dto = new CreateRoleDto
        {
            Name = "Cashier",
            SystemRole = SystemRole.Cashier
        };

        // Act
        var act = () => _createHandler.Handle(new CreateRoleCommand(dto), CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Cashier*already exists*");
        await _roleRepo.DidNotReceive().AddAsync(Arg.Any<Role>());
        await _uow.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateRole_WhenKeepingOwnName_SucceedsAndExcludesSelfFromDuplicateCheck()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var existing = new Role
        {
            Id = roleId,
            TenantId = tenantId,
            Name = "General Management",
            SystemRole = SystemRole.Manager,
            Permissions = System.Text.Json.JsonDocument.Parse("{}")
        };

        _roleRepo.GetByIdAsync(roleId).Returns(existing);
        _roleRepo.ExistsByNameAsync(tenantId, "General Management", roleId).Returns(false);

        var dto = new UpdateRoleDto
        {
            Id = roleId,
            Name = "General Management",
            SystemRole = SystemRole.Manager,
            Description = "Second to the owner",
            Permissions = new Dictionary<string, bool> { ["MANAGE_STAFF"] = true }
        };

        // Act
        await _updateHandler.Handle(new UpdateRoleCommand(roleId, dto), CancellationToken.None);

        // Assert
        existing.SystemRole.Should().Be(SystemRole.Manager);
        existing.Description.Should().Be("Second to the owner");
        await _roleRepo.Received(1).ExistsByNameAsync(tenantId, "General Management", roleId);
        await _uow.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateRole_WhenRenamingToAnotherExistingRoleInSameTenant_ThrowsInvalidOperationException()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var existing = new Role
        {
            Id = roleId,
            TenantId = tenantId,
            Name = "Shift Lead",
            SystemRole = SystemRole.Supervisor,
            Permissions = System.Text.Json.JsonDocument.Parse("{}")
        };

        _roleRepo.GetByIdAsync(roleId).Returns(existing);
        _roleRepo.ExistsByNameAsync(tenantId, "Cashier", roleId).Returns(true);

        var dto = new UpdateRoleDto
        {
            Id = roleId,
            Name = "Cashier",
            SystemRole = SystemRole.Supervisor
        };

        // Act
        var act = () => _updateHandler.Handle(new UpdateRoleCommand(roleId, dto), CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Cashier*already exists*");
        await _uow.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
