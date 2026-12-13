using System;
using POS.Domain.Common;

namespace POS.Domain.Entities;

public class AiChatAttachment : BaseEntity
{
    public Guid? TenantId { get; set; }
    public required Guid UserId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? MessageId { get; set; }

    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long FileSizeBytes { get; set; }

    // "Cloudinary" | "Postgres"
    public required string StorageProvider { get; set; }
    public string? CloudinaryPublicId { get; set; }
    public string? CloudinaryResourceType { get; set; } // "image" | "raw"
    public string? StorageUrl { get; set; }

    // Only populated when Cloudinary env keys are absent (dev/fallback mode)
    public byte[]? FallbackFileBytes { get; set; }
    public string? ExtractedTextPreview { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
