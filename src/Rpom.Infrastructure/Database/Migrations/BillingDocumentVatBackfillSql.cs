namespace Rpom.Infrastructure.Database.Migrations;

internal static class BillingDocumentVatBackfillSql
{
    internal const string AllocateServiceChargeVat =
        """
        WITH ticket_targets AS (
            SELECT ticket.id AS ticket_id,
                   ROUND(
                       SUM(item.service_charge_amount) * ticket.service_charge_vat_percent / 100,
                       0) AS target_vat_sc,
                   SUM(item.vat_sc_amount) AS current_vat_sc,
                   COALESCE(SUM(item.vat_sc_amount) FILTER (
                       WHERE item.service_charge_amount <= 0), 0) AS retained_vat_sc,
                   COALESCE(SUM(item.service_charge_amount) FILTER (
                       WHERE item.service_charge_amount > 0), 0) AS positive_service_charge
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
        raw_shares AS (
            SELECT item.id AS order_item_id,
                   target.ticket_id,
                   target.target_vat_sc - target.retained_vat_sc AS positive_target,
                   (target.target_vat_sc - target.retained_vat_sc)
                       * item.service_charge_amount
                       / target.positive_service_charge AS raw_share
            FROM public.order_items AS item
            INNER JOIN ticket_targets AS target ON target.ticket_id = item.ticket_id
            WHERE item.status <> 'CANCELLED'
              AND item.quantity <> 0
              AND item.service_charge_amount > 0
              AND target.positive_service_charge > 0
              AND target.target_vat_sc >= target.retained_vat_sc
        ),
        base_shares AS (
            SELECT share.*,
                   FLOOR(share.raw_share * 100) / 100 AS base_share
            FROM raw_shares AS share
        ),
        ranked_shares AS (
            SELECT share.*,
                   ROW_NUMBER() OVER (
                       PARTITION BY share.ticket_id
                       ORDER BY share.raw_share - share.base_share DESC,
                                share.order_item_id) AS remainder_rank,
                   ROUND((
                       share.positive_target
                       - SUM(share.base_share) OVER (PARTITION BY share.ticket_id)
                   ) * 100, 0) AS remainder_cents
            FROM base_shares AS share
        ),
        allocation AS (
            SELECT share.order_item_id,
                   share.base_share
                       + CASE WHEN share.remainder_rank <= share.remainder_cents
                           THEN 0.01 ELSE 0 END AS amount
            FROM ranked_shares AS share
        )
        UPDATE public.order_items AS carrier
        SET vat_sc_amount = allocation.amount,
            vat_amount = carrier.vat_amount + allocation.amount - carrier.vat_sc_amount,
            line_total = carrier.line_total + allocation.amount - carrier.vat_sc_amount
        FROM allocation
        WHERE carrier.id = allocation.order_item_id;
        """;

    internal const string SynchronizeTicketHeaders =
        """
        WITH rounding AS (
            SELECT
                COALESCE((SELECT config.digits::integer
                          FROM public.rounding_configs AS config
                          WHERE config.key_code = 'I_ROUNDTICKETVAT'), 0) AS vat_digits,
                COALESCE((SELECT config.digits::integer
                          FROM public.rounding_configs AS config
                          WHERE config.key_code = 'I_ROUNDTICKETTOTAL'), 0) AS total_digits,
                COALESCE((SELECT config.digits::integer
                          FROM public.rounding_configs AS config
                          WHERE config.key_code = 'I_ROUNDTICKETADJUST'), 2) AS adjustment_digits
        ),
        line_sums AS (
            SELECT ticket.id AS ticket_id,
                   SUM(item.vat_amount) AS vat_amount,
                   SUM(item.line_total) AS total_amount
            FROM public.tickets AS ticket
            INNER JOIN public.order_items AS item ON item.ticket_id = ticket.id
            WHERE ticket.status = 'OPEN'
              AND item.status <> 'CANCELLED'
              AND item.quantity <> 0
            GROUP BY ticket.id
        ),
        totals AS (
            SELECT sums.ticket_id,
                   ROUND(sums.vat_amount, rounding.vat_digits) AS vat_amount,
                   ROUND(sums.total_amount, rounding.total_digits) AS total_amount,
                   rounding.adjustment_digits
            FROM line_sums AS sums
            CROSS JOIN rounding
        )
        UPDATE public.tickets AS ticket
        SET vat_amount = totals.vat_amount,
            total_amount = totals.total_amount,
            rounding_adjustment = ROUND(
                totals.total_amount - (
                    ticket.subtotal - ticket.discount_amount
                    + ticket.service_charge_amount + totals.vat_amount),
                totals.adjustment_digits),
            refund_amount = GREATEST(0, ticket.paid_amount - totals.total_amount)
        FROM totals
        WHERE ticket.id = totals.ticket_id
          AND ticket.status = 'OPEN';
        """;
}
