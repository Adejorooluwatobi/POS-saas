using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using POS.Domain.Entities;

namespace POS.Infrastructure.Data.Configurations;

public class AiChatSessionConfiguration : IEntityTypeConfiguration<AiChatSession>
{
    public void Configure(EntityTypeBuilder<AiChatSession> builder)
    {
        builder.ToTable("ai_chat_sessions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title)
            .IsRequired()
            .HasMaxLength(160);

        builder.Property(x => x.IsArchived)
            .HasDefaultValue(false);

        builder.HasIndex(x => new { x.UserId, x.TenantId, x.IsArchived, x.UpdatedAt });

        builder.HasMany(x => x.Messages)
            .WithOne(m => m.Session)
            .HasForeignKey(m => m.SessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class AiChatMessageConfiguration : IEntityTypeConfiguration<AiChatMessage>
{
    public void Configure(EntityTypeBuilder<AiChatMessage> builder)
    {
        builder.ToTable("ai_chat_messages");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Role)
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(x => x.Content)
            .IsRequired();

        builder.Property(x => x.ProviderUsed)
            .HasMaxLength(120);

        builder.Property(x => x.FeedbackNote)
            .HasMaxLength(500);

        builder.HasIndex(x => new { x.SessionId, x.CreatedAt });
    }
}

public class AiChatAttachmentConfiguration : IEntityTypeConfiguration<AiChatAttachment>
{
    public void Configure(EntityTypeBuilder<AiChatAttachment> builder)
    {
        builder.ToTable("ai_chat_attachments");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FileName)
            .IsRequired()
            .HasMaxLength(260);

        builder.Property(x => x.ContentType)
            .IsRequired()
            .HasMaxLength(120);

        builder.Property(x => x.StorageProvider)
            .IsRequired()
            .HasMaxLength(40);

        builder.Property(x => x.CloudinaryPublicId)
            .HasMaxLength(320);

        builder.Property(x => x.CloudinaryResourceType)
            .HasMaxLength(32);

        builder.Property(x => x.StorageUrl)
            .HasMaxLength(1024);

        builder.Property(x => x.ExtractedTextPreview)
            .HasMaxLength(1000);

        builder.HasIndex(x => new { x.UserId, x.SessionId, x.CreatedAt });
        builder.HasIndex(x => x.MessageId);
    }
}
