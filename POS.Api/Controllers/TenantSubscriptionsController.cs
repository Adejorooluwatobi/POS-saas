using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using POS.Application.Commands.TenantSubscription.Cancel;
using POS.Application.Commands.TenantSubscription.Update;
using POS.Application.DTOs;
using POS.Application.Queries.TenantSubscription.GetByTenant;

namespace POS.Api.Controllers;

[ApiController]
[Route("api/subscriptions")]
[Authorize(Policy = "AdminOnly")]
public class TenantSubscriptionsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IMemoryCache _cache;

    public TenantSubscriptionsController(IMediator mediator, IMemoryCache cache)
    {
        _mediator = mediator;
        _cache = cache;
    }

    /// <summary>Returns the active subscription for a tenant.</summary>
    [HttpGet("{tenantId:guid}")]
    public async Task<IActionResult> GetByTenant(Guid tenantId)
    {
        var result = await _mediator.Send(new GetSubscriptionByTenantQuery(tenantId));
        return result is null ? NotFound() : Ok(result);
    }

    /// <summary>Upgrades or downgrades the subscription plan / billing cycle.</summary>
    [HttpPut("{tenantId:guid}")]
    [Authorize(Policy = "SuperAdminOnly")]
    public async Task<IActionResult> Update(Guid tenantId, [FromBody] UpdateSubscriptionDto dto)
    {
        var result = await _mediator.Send(new UpdateSubscriptionCommand(tenantId, dto));
        _cache.Remove($"tenant_sub_status_{tenantId}");
        return Ok(result);
    }

    /// <summary>Cancels the subscription for a tenant.</summary>
    [HttpDelete("{tenantId:guid}")]
    [Authorize(Policy = "SuperAdminOnly")]
    public async Task<IActionResult> Cancel(Guid tenantId)
    {
        await _mediator.Send(new CancelSubscriptionCommand(tenantId));
        _cache.Remove($"tenant_sub_status_{tenantId}");
        return NoContent();
    }
}
