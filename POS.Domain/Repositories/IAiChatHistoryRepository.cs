using POS.Domain.Entities;

namespace POS.Domain.Repositories;

public interface IAiChatSessionRepository : IGenericRepository<AiChatSession>
{
}

public interface IAiChatMessageRepository : IGenericRepository<AiChatMessage>
{
}

public interface IAiChatAttachmentRepository : IGenericRepository<AiChatAttachment>
{
}
