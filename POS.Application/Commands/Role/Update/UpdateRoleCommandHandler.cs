using AutoMapper;
using MediatR;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;

namespace POS.Application.Commands.Role.Update;

public class UpdateRoleCommandHandler : IRequestHandler<UpdateRoleCommand>
{
    private readonly IRoleRepository _repository;
    private readonly IUnitOfWork _uow;
    private readonly IMapper _mapper;

    public UpdateRoleCommandHandler(IRoleRepository repository, IUnitOfWork uow, IMapper mapper)
    {
        _repository = repository;
        _uow = uow;
        _mapper = mapper;
    }

    public async Task Handle(UpdateRoleCommand request, CancellationToken cancellationToken)
    {
        var entity = await _repository.GetByIdAsync(request.Id)
            ?? throw new KeyNotFoundException($"Role {request.Id} not found.");

        var roleName = request.Dto.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(roleName))
            throw new InvalidOperationException("Role name is required.");

        if (await _repository.ExistsByNameAsync(entity.TenantId, roleName, entity.Id))
            throw new InvalidOperationException($"A role named '{roleName}' already exists in your organization.");

        _mapper.Map(request.Dto, entity);
        entity.Name = roleName;
        _repository.Update(entity);
        await _uow.SaveChangesAsync(cancellationToken);
    }
}
