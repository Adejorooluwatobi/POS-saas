using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace POS.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiChatAttachmentsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_chat_attachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    FileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    StorageProvider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CloudinaryPublicId = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    CloudinaryResourceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    StorageUrl = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    FallbackFileBytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    ExtractedTextPreview = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_chat_attachments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_chat_attachments_MessageId",
                table: "ai_chat_attachments",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_chat_attachments_UserId_SessionId_CreatedAt",
                table: "ai_chat_attachments",
                columns: new[] { "UserId", "SessionId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_chat_attachments");
        }
    }
}
