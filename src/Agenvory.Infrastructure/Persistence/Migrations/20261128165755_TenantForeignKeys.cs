using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agenvory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_organization_id",
                table: "refresh_tokens",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_messages_organization_id",
                table: "messages",
                column: "organization_id");

            migrationBuilder.AddForeignKey(
                name: "fk_agent_executions_organizations_organization_id",
                table: "agent_executions",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_agent_runs_organizations_organization_id",
                table: "agent_runs",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_agents_organizations_organization_id",
                table: "agents",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_approvals_organizations_organization_id",
                table: "approvals",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_conversations_organizations_organization_id",
                table: "conversations",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_memories_organizations_organization_id",
                table: "memories",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_messages_organizations_organization_id",
                table: "messages",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_refresh_tokens_organizations_organization_id",
                table: "refresh_tokens",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_tool_executions_organizations_organization_id",
                table: "tool_executions",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_usage_records_organizations_organization_id",
                table: "usage_records",
                column: "organization_id",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_agent_executions_organizations_organization_id",
                table: "agent_executions");

            migrationBuilder.DropForeignKey(
                name: "fk_agent_runs_organizations_organization_id",
                table: "agent_runs");

            migrationBuilder.DropForeignKey(
                name: "fk_agents_organizations_organization_id",
                table: "agents");

            migrationBuilder.DropForeignKey(
                name: "fk_approvals_organizations_organization_id",
                table: "approvals");

            migrationBuilder.DropForeignKey(
                name: "fk_conversations_organizations_organization_id",
                table: "conversations");

            migrationBuilder.DropForeignKey(
                name: "fk_memories_organizations_organization_id",
                table: "memories");

            migrationBuilder.DropForeignKey(
                name: "fk_messages_organizations_organization_id",
                table: "messages");

            migrationBuilder.DropForeignKey(
                name: "fk_refresh_tokens_organizations_organization_id",
                table: "refresh_tokens");

            migrationBuilder.DropForeignKey(
                name: "fk_tool_executions_organizations_organization_id",
                table: "tool_executions");

            migrationBuilder.DropForeignKey(
                name: "fk_usage_records_organizations_organization_id",
                table: "usage_records");

            migrationBuilder.DropIndex(
                name: "ix_refresh_tokens_organization_id",
                table: "refresh_tokens");

            migrationBuilder.DropIndex(
                name: "ix_messages_organization_id",
                table: "messages");
        }
    }
}
