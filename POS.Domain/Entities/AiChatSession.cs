using System;
using System.Collections.Generic;
using POS.Domain.Common;

namespace POS.Domain.Entities;

public class AiChatSession : BaseEntity
{
    public Guid? TenantId { get; set; }
    public required Guid UserId { get; set; }
    public Guid? StoreId { get; set; }
    public required string Title { get; set; }
    public bool IsArchived { get; set; } = false;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<AiChatMessage> Messages { get; set; } = [];
}
