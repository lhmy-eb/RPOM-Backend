using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleAndAssignment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "schedules",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    week_start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "DRAFT"),
                    source_template_id = table.Column<int>(type: "integer", nullable: true),
                    generation_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    published_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedules", x => x.id);
                    table.CheckConstraint("ck_schedule_status", "status IN ('DRAFT', 'PUBLISHED', 'DELETED')");
                });

            migrationBuilder.CreateTable(
                name: "schedule_assignments",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    schedule_id = table.Column<int>(type: "integer", nullable: false),
                    work_date = table.Column<DateOnly>(type: "date", nullable: false),
                    shift_id = table.Column<int>(type: "integer", nullable: false),
                    role_id = table.Column<int>(type: "integer", nullable: false),
                    staff_account_id = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_schedule_assignments", x => x.id);
                    table.ForeignKey(
                        name: "fk_schedule_assignments_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "public",
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_schedule_assignments_schedules_schedule_id",
                        column: x => x.schedule_id,
                        principalSchema: "public",
                        principalTable: "schedules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_schedule_assignments_shifts_shift_id",
                        column: x => x.shift_id,
                        principalSchema: "public",
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_schedule_assignments_staff_accounts_staff_account_id",
                        column: x => x.staff_account_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_schedule_assignments_role_id",
                schema: "public",
                table: "schedule_assignments",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_schedule_assignments_schedule_id",
                schema: "public",
                table: "schedule_assignments",
                column: "schedule_id");

            migrationBuilder.CreateIndex(
                name: "ix_schedule_assignments_shift_id",
                schema: "public",
                table: "schedule_assignments",
                column: "shift_id");

            migrationBuilder.CreateIndex(
                name: "ix_schedule_assignments_staff_account_id_work_date",
                schema: "public",
                table: "schedule_assignments",
                columns: new[] { "staff_account_id", "work_date" });

            migrationBuilder.CreateIndex(
                name: "ux_schedule_week_live",
                schema: "public",
                table: "schedules",
                column: "week_start_date",
                unique: true,
                filter: "status <> 'DELETED'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "schedule_assignments",
                schema: "public");

            migrationBuilder.DropTable(
                name: "schedules",
                schema: "public");
        }
    }
}
