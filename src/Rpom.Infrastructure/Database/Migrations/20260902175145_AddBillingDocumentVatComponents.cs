using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingDocumentVatComponents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "total_vat_item",
                schema: "public",
                table: "ticket_item_sums",
                type: "numeric(22,2)",
                precision: 22,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "total_vat_sc",
                schema: "public",
                table: "ticket_item_sums",
                type: "numeric(22,2)",
                precision: 22,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "service_charge_vat_percent",
                schema: "public",
                table: "ticket_invoices",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "vat_item_amount",
                schema: "public",
                table: "ticket_invoice_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "vat_sc_amount",
                schema: "public",
                table: "ticket_invoice_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "total_vat_item",
                schema: "public",
                table: "ticket_item_sums");

            migrationBuilder.DropColumn(
                name: "total_vat_sc",
                schema: "public",
                table: "ticket_item_sums");

            migrationBuilder.DropColumn(
                name: "service_charge_vat_percent",
                schema: "public",
                table: "ticket_invoices");

            migrationBuilder.DropColumn(
                name: "vat_item_amount",
                schema: "public",
                table: "ticket_invoice_lines");

            migrationBuilder.DropColumn(
                name: "vat_sc_amount",
                schema: "public",
                table: "ticket_invoice_lines");
        }
    }
}
