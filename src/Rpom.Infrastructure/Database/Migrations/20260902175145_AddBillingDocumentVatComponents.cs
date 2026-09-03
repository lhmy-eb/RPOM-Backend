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
            migrationBuilder.Sql(
                """
                WITH ticket_deltas AS (
                    SELECT ticket.id AS ticket_id,
                           ROUND(
                               SUM(item.service_charge_amount) * ticket.service_charge_vat_percent / 100,
                               0) - SUM(item.vat_sc_amount) AS delta,
                           ticket.service_charge_vat_percent AS vat_percent
                    FROM public.tickets AS ticket
                    INNER JOIN public.order_items AS item ON item.ticket_id = ticket.id
                    WHERE ticket.status = 'OPEN'
                      AND item.status <> 'CANCELLED'
                      AND item.quantity <> 0
                    GROUP BY ticket.id, ticket.service_charge_vat_percent
                    HAVING ROUND(
                               SUM(item.service_charge_amount) * ticket.service_charge_vat_percent / 100,
                               0) <> SUM(item.vat_sc_amount)
                ),
                ranked_carriers AS (
                    SELECT item.id AS order_item_id,
                           delta.delta,
                           ROW_NUMBER() OVER (
                               PARTITION BY item.ticket_id
                               ORDER BY
                                   CASE
                                       WHEN delta.delta > 0 THEN
                                           item.service_charge_amount * delta.vat_percent / 100
                                           - item.vat_sc_amount
                                       ELSE
                                           item.vat_sc_amount
                                           - item.service_charge_amount * delta.vat_percent / 100
                                   END DESC,
                                   item.id) AS carrier_rank
                    FROM public.order_items AS item
                    INNER JOIN ticket_deltas AS delta ON delta.ticket_id = item.ticket_id
                    WHERE item.status <> 'CANCELLED'
                      AND item.quantity <> 0
                      AND item.service_charge_amount > 0
                      AND (delta.delta > 0 OR item.vat_sc_amount > 0)
                ),
                allocation AS (
                    SELECT ranked.order_item_id,
                           CASE
                               WHEN ranked.carrier_rank <= FLOOR(ABS(ranked.delta)) THEN SIGN(ranked.delta)
                               ELSE SIGN(ranked.delta)
                                    * (ABS(ranked.delta) - FLOOR(ABS(ranked.delta)))
                           END AS amount
                    FROM ranked_carriers AS ranked
                    WHERE ranked.carrier_rank <= CEIL(ABS(ranked.delta))
                )
                UPDATE public.order_items AS carrier
                SET vat_sc_amount = carrier.vat_sc_amount + allocation.amount,
                    vat_amount = carrier.vat_amount + allocation.amount,
                    line_total = carrier.line_total + allocation.amount
                FROM allocation
                WHERE carrier.id = allocation.order_item_id;
                """);

            // Only VAT changed, so move TotalAmount by the same delta and preserve any pre-existing
            // header rounding adjustment. RefundAmount follows the normal recompute formula.
            migrationBuilder.Sql(
                """
                WITH totals AS (
                    SELECT ticket.id AS ticket_id,
                           SUM(item.vat_amount) AS vat_amount,
                           ticket.total_amount
                               + (SUM(item.vat_amount) - ticket.vat_amount) AS total_amount
                    FROM public.tickets AS ticket
                    INNER JOIN public.order_items AS item ON item.ticket_id = ticket.id
                    WHERE ticket.status = 'OPEN'
                      AND item.status <> 'CANCELLED'
                      AND item.quantity <> 0
                    GROUP BY ticket.id, ticket.total_amount, ticket.vat_amount
                )
                UPDATE public.tickets AS ticket
                SET vat_amount = totals.vat_amount,
                    total_amount = totals.total_amount,
                    refund_amount = GREATEST(0, ticket.paid_amount - totals.total_amount)
                FROM totals
                WHERE ticket.id = totals.ticket_id
                  AND ticket.status = 'OPEN';
                """);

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
