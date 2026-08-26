using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAnalysisPromptVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "report_context_json",
                schema: "public",
                table: "ai_messages",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_analysis_prompt_versions",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    scope_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    scope = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    report_type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    content = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    restored_from_id = table.Column<long>(type: "bigint", nullable: true),
                    created_by_staff_id = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_analysis_prompt_versions", x => x.id);
                    table.CheckConstraint("ck_ai_analysis_prompt_scope", "scope IN ('GLOBAL','REPORT')");
                    table.ForeignKey(
                        name: "fk_ai_analysis_prompt_versions_ai_analysis_prompt_versions_res",
                        column: x => x.restored_from_id,
                        principalSchema: "public",
                        principalTable: "ai_analysis_prompt_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_ai_analysis_prompt_versions_staff_accounts_created_by_staff",
                        column: x => x.created_by_staff_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_prompt_versions_created_by_staff_id",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                column: "created_by_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_prompt_versions_restored_from_id",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                column: "restored_from_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_prompt_versions_scope_key",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                column: "scope_key",
                unique: true,
                filter: "is_active = true");

            migrationBuilder.CreateIndex(
                name: "ix_ai_analysis_prompt_versions_scope_key_version_number",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                columns: new[] { "scope_key", "version_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_analysis_prompt_versions",
                schema: "public");

            migrationBuilder.DropColumn(
                name: "report_context_json",
                schema: "public",
                table: "ai_messages");
        }
    }
}
