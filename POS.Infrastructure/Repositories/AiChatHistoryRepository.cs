using POS.Domain.Entities;
using POS.Domain.Repositories;
using POS.Infrastructure.Data;

namespace POS.Infrastructure.Repositories;

public class AiChatSessionRepository : GenericRepository<AiChatSession>, IAiChatSessionRepository
{
    public AiChatSessionRepository(RetailOsDbContext context) : base(context) { }
}

public class AiChatMessageRepository : GenericRepository<AiChatMessage>, IAiChatMessageRepository
{
    public AiChatMessageRepository(RetailOsDbContext context) : base(context) { }
}

public class AiChatAttachmentRepository : GenericRepository<AiChatAttachment>, IAiChatAttachmentRepository
{
    public AiChatAttachmentRepository(RetailOsDbContext context) : base(context) { }
}
