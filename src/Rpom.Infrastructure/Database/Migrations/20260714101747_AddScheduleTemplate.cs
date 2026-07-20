using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "schedule_templates",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedule_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "schedule_template_lines",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    schedule_template_id = table.Column<int>(type: "integer", nullable: false),
                    day_of_week = table.Column<byte>(type: "smallint", nullable: false),
                    shift_id = table.Column<int>(type: "integer", nullable: false),
                    role_id = table.Column<int>(type: "integer", nullable: false),
                    required_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedule_template_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_schedule_template_lines_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "public",
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_schedule_template_lines_schedule_templates_schedule_templat",
                        column: x => x.schedule_template_id,
                        principalSchema: "public",
                        principalTable: "schedule_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_schedule_template_lines_shifts_shift_id",
                        column: x => x.shift_id,
                        principalSchema: "public",
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_schedule_template_lines_role_id",
                schema: "public",
                table: "schedule_template_lines",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_schedule_template_lines_schedule_template_id_day_of_week_sh",
                schema: "public",
                table: "schedule_template_lines",
                columns: new[] { "schedule_template_id", "day_of_week", "shift_id", "role_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_schedule_template_lines_shift_id",
                schema: "public",
                table: "schedule_template_lines",
                column: "shift_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "schedule_template_lines",
                schema: "public");

            migrationBuilder.DropTable(
                name: "schedule_templates",
                schema: "public");
        }
    }
}
