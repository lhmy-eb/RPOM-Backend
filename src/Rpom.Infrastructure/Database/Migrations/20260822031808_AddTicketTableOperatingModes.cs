using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddTicketTableOperatingModes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ticket_invoice_tables",
                schema: "public",
                columns: table => new
                {
                    ticket_invoice_id = table.Column<long>(type: "bigint", nullable: false),
                    table_id = table.Column<int>(type: "integer", nullable: false),
                    table_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_invoice_tables", x => new { x.ticket_invoice_id, x.table_id });
                    table.ForeignKey(
                        name: "fk_ticket_invoice_tables_ticket_invoices_ticket_invoice_id",
                        column: x => x.ticket_invoice_id,
                        principalSchema: "public",
                        principalTable: "ticket_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ticket_table_assignments",
                schema: "public",
                columns: table => new
                {
                    ticket_id = table.Column<long>(type: "bigint", nullable: false),
                    table_id = table.Column<int>(type: "integer", nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false),
                    assigned_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_table_assignments", x => new { x.ticket_id, x.table_id });
                    table.ForeignKey(
                        name: "fk_ticket_table_assignments_tables_table_id",
                        column: x => x.table_id,
                        principalSchema: "public",
                        principalTable: "tables",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_ticket_table_assignments_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalSchema: "public",
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_table_assignments_table_id",
                schema: "public",
                table: "ticket_table_assignments",
                column: "table_id");

            migrationBuilder.CreateIndex(
                name: "ux_ticket_table_assignment_primary",
                schema: "public",
                table: "ticket_table_assignments",
                column: "ticket_id",
                unique: true,
                filter: "is_primary = true");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ticket_invoice_tables",
                schema: "public");

            migrationBuilder.DropTable(
                name: "ticket_table_assignments",
                schema: "public");
        }
    }
}
