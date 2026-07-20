using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftSwapRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "shift_swap_requests",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    requester_staff_account_id = table.Column<int>(type: "integer", nullable: false),
                    requester_assignment_id = table.Column<int>(type: "integer", nullable: false),
                    requester_assignment_version = table.Column<int>(type: "integer", nullable: false),
                    target_assignment_id = table.Column<int>(type: "integer", nullable: false),
                    target_staff_account_id = table.Column<int>(type: "integer", nullable: false),
                    target_assignment_version = table.Column<int>(type: "integer", nullable: false),
                    earliest_shift_start_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "PENDING"),
                    reviewed_by_staff_account_id = table.Column<int>(type: "integer", nullable: true),
                    review_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reviewed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    escalation_email_sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shift_swap_requests", x => x.id);
                    table.CheckConstraint("ck_shift_swap_request_status", "status IN ('PENDING', 'APPROVED', 'REJECTED', 'CANCELLED', 'EXPIRED')");
                    table.ForeignKey(
                        name: "fk_shift_swap_requests_schedule_assignments_requester_assignme",
                        column: x => x.requester_assignment_id,
                        principalSchema: "public",
                        principalTable: "schedule_assignments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shift_swap_requests_schedule_assignments_target_assignment_",
                        column: x => x.target_assignment_id,
                        principalSchema: "public",
                        principalTable: "schedule_assignments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shift_swap_requests_staff_accounts_requester_staff_account_",
                        column: x => x.requester_staff_account_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shift_swap_requests_staff_accounts_target_staff_account_id",
                        column: x => x.target_staff_account_id,
                        principalSchema: "public",
                        principalTable: "staff_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_requester_assignment_id",
                schema: "public",
                table: "shift_swap_requests",
                column: "requester_assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_requester_staff_account_id",
                schema: "public",
                table: "shift_swap_requests",
                column: "requester_staff_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_status",
                schema: "public",
                table: "shift_swap_requests",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_status_earliest_shift_start_at",
                schema: "public",
                table: "shift_swap_requests",
                columns: new[] { "status", "earliest_shift_start_at" });

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_target_assignment_id",
                schema: "public",
                table: "shift_swap_requests",
                column: "target_assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_shift_swap_requests_target_staff_account_id",
                schema: "public",
                table: "shift_swap_requests",
                column: "target_staff_account_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "shift_swap_requests",
                schema: "public");
        }
    }
}
