using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agenvory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ToolExecutionAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_tool_executions_agent_executions_agent_execution_id",
                table: "tool_executions");

            migrationBuilder.AlterColumn<Guid>(
                name: "agent_execution_id",
                table: "tool_executions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "agent_name",
                table: "tool_executions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "agent_run_id",
                table: "tool_executions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "denied",
                table: "tool_executions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "tool_use_id",
                table: "tool_executions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_tool_executions_agent_run_id",
                table: "tool_executions",
                column: "agent_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_tool_executions_organization_id_tool_name",
                table: "tool_executions",
                columns: new[] { "organization_id", "tool_name" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tool_executions_agent_run_id",
                table: "tool_executions");

            migrationBuilder.DropIndex(
                name: "ix_tool_executions_organization_id_tool_name",
                table: "tool_executions");

            migrationBuilder.DropColumn(
                name: "agent_name",
                table: "tool_executions");

            migrationBuilder.DropColumn(
                name: "agent_run_id",
                table: "tool_executions");

            migrationBuilder.DropColumn(
                name: "denied",
                table: "tool_executions");

            migrationBuilder.DropColumn(
                name: "tool_use_id",
                table: "tool_executions");

            migrationBuilder.AlterColumn<Guid>(
                name: "agent_execution_id",
                table: "tool_executions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "fk_tool_executions_agent_executions_agent_execution_id",
                table: "tool_executions",
                column: "agent_execution_id",
                principalTable: "agent_executions",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
