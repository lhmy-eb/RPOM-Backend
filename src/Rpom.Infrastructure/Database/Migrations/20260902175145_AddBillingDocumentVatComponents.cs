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

            // Open tickets may have service-charge VAT rounded independently on every order line.
            // Allocate their delta before backfilling TicketItemSum so deployment itself establishes
            // the same aggregate invariant as TicketRecomputeService. There are no legacy
            // TicketInvoice rows to backfill.
            migrationBuilder.Sql(BillingDocumentVatBackfillSql.AllocateServiceChargeVat);

            // Only VAT changed, so move TotalAmount by the same delta and preserve any pre-existing
            // header rounding adjustment. RefundAmount follows the normal recompute formula.
            migrationBuilder.Sql(BillingDocumentVatBackfillSql.SynchronizeTicketHeaders);

            // Mirror TicketRecomputeService's bucket dimensions so provisional printing and
            // CloseTicket receive authoritative VAT components without requiring another edit.
            migrationBuilder.Sql(
                """
                UPDATE public.ticket_item_sums AS sums
                SET total_vat_item = source.total_vat_item,
                    total_vat_sc = source.total_vat_sc
                FROM (
                    SELECT item.ticket_id,
                           item.item_id,
                           item.uom_id,
                           item.unit_price,
                           item.choice_price_per_unit,
                           item.line_discount_percent,
                           item.ticket_discount_percent,
                           item.vat_percent,
                           item.service_charge_percent,
                           item.service_charge_vat_percent,
                           SUM(item.vat_item_amount) AS total_vat_item,
                           SUM(item.vat_sc_amount) AS total_vat_sc
                    FROM public.order_items AS item
                    WHERE item.status <> 'CANCELLED'
                      AND item.quantity <> 0
                    GROUP BY item.ticket_id,
                             item.item_id,
                             item.uom_id,
                             item.unit_price,
                             item.choice_price_per_unit,
                             item.line_discount_percent,
                             item.ticket_discount_percent,
                             item.vat_percent,
                             item.service_charge_percent,
                             item.service_charge_vat_percent
                    HAVING SUM(item.quantity) <> 0
                ) AS source
                WHERE sums.ticket_id = source.ticket_id
                  AND sums.item_id = source.item_id
                  AND sums.uom_id = source.uom_id
                  AND sums.unit_price = source.unit_price
                  AND sums.choice_price_per_unit = source.choice_price_per_unit
                  AND sums.line_discount_percent = source.line_discount_percent
                  AND sums.ticket_discount_percent = source.ticket_discount_percent
                  AND sums.vat_percent = source.vat_percent
                  AND sums.service_charge_percent = source.service_charge_percent
                  AND sums.service_charge_vat_percent = source.service_charge_vat_percent;
                """);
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
