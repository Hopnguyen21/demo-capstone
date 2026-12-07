using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AiConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_conversations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    zone_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_conversations", x => x.id);
                    table.ForeignKey("FK_ai_conversations_app_users_owner_user_id", x => x.owner_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_ai_conversations_tenants_tenant_id", x => x.tenant_id, "tenants", "id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_ai_conversations_zones_zone_id", x => x.zone_id, "zones", "id", onDelete: ReferentialAction.Restrict);
                });
            migrationBuilder.AddColumn<Guid>(name: "conversation_id", table: "ai_consultation_requests", type: "uuid", nullable: true);
            migrationBuilder.CreateIndex(name: "IX_ai_conversations_tenant_id_owner_user_id_zone_id_archived_at_utc", table: "ai_conversations", columns: new[] { "tenant_id", "owner_user_id", "zone_id", "archived_at_utc" });
            migrationBuilder.CreateIndex(name: "IX_ai_conversations_owner_user_id", table: "ai_conversations", column: "owner_user_id");
            migrationBuilder.CreateIndex(name: "IX_ai_conversations_zone_id", table: "ai_conversations", column: "zone_id");
            migrationBuilder.CreateIndex(name: "IX_ai_consultation_requests_conversation_id", table: "ai_consultation_requests", column: "conversation_id");
            migrationBuilder.AddForeignKey(name: "FK_ai_consultation_requests_ai_conversations_conversation_id", table: "ai_consultation_requests", column: "conversation_id", principalTable: "ai_conversations", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey("FK_ai_consultation_requests_ai_conversations_conversation_id", "ai_consultation_requests");
            migrationBuilder.DropIndex("IX_ai_consultation_requests_conversation_id", "ai_consultation_requests");
            migrationBuilder.DropColumn("conversation_id", "ai_consultation_requests");
            migrationBuilder.DropTable("ai_conversations");
        }
    }
}
