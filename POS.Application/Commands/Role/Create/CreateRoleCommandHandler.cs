using AutoMapper;
using MediatR;
using POS.Application.DTOs;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Entity = POS.Domain.Entities.Role;

namespace POS.Application.Commands.Role.Create;

public class CreateRoleCommandHandler : IRequestHandler<CreateRoleCommand, RoleDto>
{
    private readonly IRoleRepository _repository;
    private readonly IUnitOfWork _uow;
    private readonly IMapper _mapper;
    private readonly ITenantContext _tenantContext;

    public CreateRoleCommandHandler(IRoleRepository repository, IUnitOfWork uow, IMapper mapper, ITenantContext tenantContext)
    {
        _repository = repository;
        _uow = uow;
        _mapper = mapper;
        _tenantContext = tenantContext;
    }

    public async Task<RoleDto> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        if (!_tenantContext.TenantId.HasValue)
            throw new UnauthorizedAccessException("Tenant context is required to create a role.");

        var tenantId = _tenantContext.TenantId.Value;
        var roleName = request.Dto.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(roleName))
            throw new InvalidOperationException("Role name is required.");

        if (await _repository.ExistsByNameAsync(tenantId, roleName))
            throw new InvalidOperationException($"A role named '{roleName}' already exists in your organization.");

        var entity = _mapper.Map<Entity>(request.Dto);
        entity.TenantId = tenantId;
        entity.Name = roleName;

        await _repository.AddAsync(entity);
        await _uow.SaveChangesAsync(cancellationToken);
        return _mapper.Map<RoleDto>(entity);
    }
}
