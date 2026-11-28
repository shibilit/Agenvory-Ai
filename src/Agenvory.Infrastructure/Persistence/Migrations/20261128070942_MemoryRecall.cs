using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agenvory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MemoryRecall : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "created_by_run_id",
                table: "memories",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "expires_at",
                table: "memories",
                type: "timestamp with time zone",
                nullable: true);

            // EF scaffolded this with defaultValue "", which is not a MemorySource name --
            // any pre-existing row would then fail to materialize as an enum. A memory that
            // predates provenance tracking was written through the API by a person, so
            // 'Operator' is the honest backfill. The default is dropped straight afterwards:
            // every new row must state its own source rather than inherit one silently.
            migrationBuilder.AddColumn<string>(
                name: "source",
                table: "memories",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Operator");

            migrationBuilder.Sql(
                "ALTER TABLE memories ALTER COLUMN source DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ix_memories_created_by_run_id",
                table: "memories",
                column: "created_by_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_memories_organization_id_expires_at",
                table: "memories",
                columns: new[] { "organization_id", "expires_at" });

            // Recall is ranked full-text search, so the tsvector is a STORED GENERATED
            // column: PostgreSQL recomputes it on every write to content or category, which
            // means it cannot drift out of step with the row the way a trigger-maintained or
            // application-maintained column can. Written as raw SQL rather than mapped,
            // because mapping it would put NpgsqlTsVector on a Domain entity.
            //
            // 'english' is a literal regconfig rather than the session default -- the
            // expression has to be immutable to be allowed here at all, and a generated
            // column must mean the same thing whichever connection writes the row.
            //
            // Content outweighs category ('A' over 'B'): a memory filed under "pricing" is a
            // weaker match for "pricing" than one that actually discusses it.
            migrationBuilder.Sql("""
                ALTER TABLE memories
                    ADD COLUMN search_vector tsvector
                    GENERATED ALWAYS AS (
                        setweight(to_tsvector('english', coalesce(content, '')), 'A') ||
                        setweight(to_tsvector('english', coalesce(category, '')), 'B')
                    ) STORED;
                """);

            migrationBuilder.Sql(
                "CREATE INDEX ix_memories_search_vector ON memories USING GIN (search_vector);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS ix_memories_search_vector;");
            migrationBuilder.Sql("ALTER TABLE memories DROP COLUMN IF EXISTS search_vector;");

            migrationBuilder.DropIndex(
                name: "ix_memories_created_by_run_id",
                table: "memories");

            migrationBuilder.DropIndex(
                name: "ix_memories_organization_id_expires_at",
                table: "memories");

            migrationBuilder.DropColumn(
                name: "created_by_run_id",
                table: "memories");

            migrationBuilder.DropColumn(
                name: "expires_at",
                table: "memories");

            migrationBuilder.DropColumn(
                name: "source",
                table: "memories");
        }
    }
}
