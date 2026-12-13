using System;
using POS.Domain.Common;

namespace POS.Domain.Entities;

public class AiChatMessage : BaseEntity
{
    public required Guid SessionId { get; set; }
    public required string Role { get; set; } // "user" | "assistant"
    public required string Content { get; set; }
    public string? ProviderUsed { get; set; }
    public string? ExecutedToolsJson { get; set; }
    public string? ActionCardsJson { get; set; }
    public short? FeedbackRating { get; set; } // 1 = Thumbs Up, -1 = Thumbs Down
    public string? FeedbackNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public AiChatSession Session { get; set; } = null!;
}
