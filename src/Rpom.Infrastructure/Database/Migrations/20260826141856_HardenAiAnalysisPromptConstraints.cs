using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class HardenAiAnalysisPromptConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_analysis_prompt_scope_shape",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                sql: "(scope = 'GLOBAL' AND scope_key = 'GLOBAL' AND report_type IS NULL) OR (scope = 'REPORT' AND report_type IS NOT NULL AND scope_key = 'REPORT:' || report_type)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_analysis_prompt_version_positive",
                schema: "public",
                table: "ai_analysis_prompt_versions",
                sql: "version_number > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_analysis_prompt_scope_shape",
                schema: "public",
                table: "ai_analysis_prompt_versions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_analysis_prompt_version_positive",
                schema: "public",
                table: "ai_analysis_prompt_versions");
        }
    }
}
