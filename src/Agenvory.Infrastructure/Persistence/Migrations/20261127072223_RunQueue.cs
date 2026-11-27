using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agenvory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RunQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "attempt_count",
                table: "agent_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "cancel_requested",
                table: "agent_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "claimed_at",
                table: "agent_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "claimed_by",
                table: "agent_runs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "started_at",
                table: "agent_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_agent_runs_lease",
                table: "agent_runs",
                columns: new[] { "status", "claimed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_agent_runs_queue",
                table: "agent_runs",
                columns: new[] { "status", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_agent_runs_lease",
                table: "agent_runs");

            migrationBuilder.DropIndex(
                name: "ix_agent_runs_queue",
                table: "agent_runs");

            migrationBuilder.DropColumn(
                name: "attempt_count",
                table: "agent_runs");

            migrationBuilder.DropColumn(
                name: "cancel_requested",
                table: "agent_runs");

            migrationBuilder.DropColumn(
                name: "claimed_at",
                table: "agent_runs");

            migrationBuilder.DropColumn(
                name: "claimed_by",
                table: "agent_runs");

            migrationBuilder.DropColumn(
                name: "started_at",
                table: "agent_runs");
        }
    }
}
