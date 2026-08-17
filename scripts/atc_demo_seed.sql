-- ATC demo seed — re-runnable and deterministic.
--   Part 0: validate the exact curated Bếp Nóng and presentation context contract.
--   Part 1: set the exact PrepMinutes used by the curated Bếp Nóng scenario.
--   Part 2: recreate one marker-owned technical Ticket/Order context.
--   Part 3: synthetic cook-time history for the nine curated dishes, seven samples each.
--           Rows marked notes='__ATC_SEED__' for idempotency + cleanup.
--
-- Run:   docker compose exec -T postgres psql -U postgres -d rpom < scripts/atc_demo_seed.sql
-- Undo:  DELETE FROM order_items WHERE notes='__ATC_SEED__';
--        DELETE FROM orders WHERE notes='__ATC_SEED_CONTEXT__';
--        DELETE FROM tickets WHERE notes='__ATC_SEED_CONTEXT__';

\set ON_ERROR_STOP on
BEGIN;

-- ---------- Part 0: exact curated-item preflight ----------
DO $$
BEGIN
  IF (
    SELECT count(*)
    FROM (VALUES
      ( 5, 'KV_GOI_005', 'Nộm sứa hoa chuối'),
      (10, 'KV_GOI_010', 'Gỏi tôm càng'),
      (12, 'KV_GOI_012', 'Gỏi gà xé phay'),
      (42, 'MC_COM_042', 'Cơm gà Hải Nam'),
      (60, 'MC_PHO_060', 'Phở gà'),
      (62, 'MC_PHO_062', 'Bún bò Huế'),
      (76, 'MC_MI_076', 'Mì xào hải sản'),
      (89, 'LN_LAU_089', 'Lẩu hải sản'),
      (91, 'LN_LAU_091', 'Lẩu riêu cua bắp bò')
    ) AS e(item_id, item_code, item_name)
    JOIN items i ON i.id = e.item_id
                AND i.code = e.item_code
                AND i.name = e.item_name
    JOIN kitchen_stations ks ON ks.id = i.kitchen_station_id
                            AND ks.code = 'BN'
                            AND ks.is_active
  ) <> 9 THEN
    RAISE EXCEPTION 'ATC seed requires the exact nine curated items at active station BN';
  END IF;

  IF NOT EXISTS (
    SELECT 1
    FROM cash_drawer_sessions cds
    JOIN counters c ON c.id = cds.counter_id
    WHERE c.name = 'Quầy Trung Tâm'
  ) THEN
    RAISE EXCEPTION 'ATC seed requires presentation report history with a Quầy Trung Tâm drawer';
  END IF;

  IF NOT EXISTS (
    SELECT 1
    FROM tables tb
    JOIN areas a ON a.id = tb.area_id AND a.name = 'Sảnh chính'
    JOIN counters c ON c.id = a.counter_id AND c.name = 'Quầy Trung Tâm'
    WHERE tb.code = 'T10' AND tb.is_active AND a.is_active AND c.is_active
  ) THEN
    RAISE EXCEPTION 'ATC seed requires active presentation table T10 at Quầy Trung Tâm/Sảnh chính';
  END IF;

  IF NOT EXISTS (SELECT 1 FROM staff_accounts WHERE username = 'order01' AND is_active) THEN
    RAISE EXCEPTION 'ATC seed requires active bootstrap account order01';
  END IF;

  IF NOT EXISTS (SELECT 1 FROM cancellation_reasons WHERE code = 'OTHER' AND is_active) THEN
    RAISE EXCEPTION 'ATC seed requires active cancellation reason OTHER';
  END IF;
END $$;

-- ---------- Part 1: exact scenario PrepMinutes ----------
WITH expected(item_id, item_code, item_name, prep_minutes) AS (VALUES
  ( 5, 'KV_GOI_005', 'Nộm sứa hoa chuối',     5),
  (10, 'KV_GOI_010', 'Gỏi tôm càng',           5),
  (12, 'KV_GOI_012', 'Gỏi gà xé phay',         5),
  (42, 'MC_COM_042', 'Cơm gà Hải Nam',        15),
  (60, 'MC_PHO_060', 'Phở gà',                12),
  (62, 'MC_PHO_062', 'Bún bò Huế',            12),
  (76, 'MC_MI_076', 'Mì xào hải sản',         10),
  (89, 'LN_LAU_089', 'Lẩu hải sản',           25),
  (91, 'LN_LAU_091', 'Lẩu riêu cua bắp bò',  25)
)
UPDATE items i
SET prep_minutes = e.prep_minutes,
    updated_at = now()
FROM expected e
WHERE i.id = e.item_id
  AND i.code = e.item_code
  AND i.name = e.item_name
  AND i.prep_minutes IS DISTINCT FROM e.prep_minutes;

-- ---------- Part 2: isolated technical context ----------
DELETE FROM order_items WHERE notes = '__ATC_SEED__';
DELETE FROM orders WHERE notes = '__ATC_SEED_CONTEXT__';
DELETE FROM tickets WHERE notes = '__ATC_SEED_CONTEXT__';

WITH session_context AS (
  SELECT cds.id AS cash_drawer_session_id, cds.counter_id, cds.shift_id
  FROM cash_drawer_sessions cds
  JOIN counters c ON c.id = cds.counter_id
  WHERE c.name = 'Quầy Trung Tâm'
  ORDER BY cds.id DESC
  LIMIT 1
)
INSERT INTO tickets (
  code, table_id, area_id, counter_id, cash_drawer_session_id, shift_id,
  guest_count, waiter_staff_id, status, opened_at, cancelled_at,
  cancellation_reason_id, cancellation_note, notes, created_at, updated_at
)
SELECT
  '__ATC_SEED_CONTEXT__', tb.id, a.id, c.id, sc.cash_drawer_session_id, sc.shift_id,
  1, staff.id, 'CANCELLED', now() - interval '9 days', now(),
  reason.id, 'Technical context for deterministic ATC timing history',
  '__ATC_SEED_CONTEXT__', now() - interval '9 days', now()
FROM tables tb
JOIN areas a ON a.id = tb.area_id AND a.name = 'Sảnh chính' AND a.is_active
JOIN counters c ON c.id = a.counter_id AND c.name = 'Quầy Trung Tâm' AND c.is_active
JOIN session_context sc ON sc.counter_id = c.id
CROSS JOIN staff_accounts staff
CROSS JOIN cancellation_reasons reason
WHERE tb.code = 'T10'
  AND tb.is_active
  AND staff.username = 'order01'
  AND staff.is_active
  AND reason.code = 'OTHER'
  AND reason.is_active;

INSERT INTO orders (
  ticket_id, order_number, status, sent_at, created_by_staff_id,
  notes, created_at, updated_at
)
SELECT
  ticket.id, 1, 'DONE', now() - interval '8 days', staff.id,
  '__ATC_SEED_CONTEXT__', now() - interval '8 days', now()
FROM tickets ticket
JOIN staff_accounts staff ON staff.username = 'order01' AND staff.is_active
WHERE ticket.notes = '__ATC_SEED_CONTEXT__';

-- ---------- Part 3: synthetic cook-time history (curated only) ----------
WITH context AS (
  SELECT o.id AS order_id, o.ticket_id
  FROM orders o
  JOIN tickets t ON t.id = o.ticket_id
  WHERE o.notes = '__ATC_SEED_CONTEXT__'
    AND t.notes = '__ATC_SEED_CONTEXT__'
),
targets AS (
  SELECT i.id, i.code, i.name, i.kitchen_station_id,
         u.id AS uom_id, u.code AS uom_code, u.name AS uom_name
  FROM (VALUES
    (5),(10),(12),(42),(60),(62),(76),(89),(91)
  ) AS e(item_id)
  JOIN items i ON i.id = e.item_id
  JOIN kitchen_stations ks ON ks.id = i.kitchen_station_id AND ks.code = 'BN'
  JOIN uoms u ON u.id = i.base_uom_id
),
exact_history(item_id, d1_to_d7) AS (
  -- Array index 1 is D-1 (yesterday); index 7 is D-7.
  VALUES
    ( 5, ARRAY[ 7, 6, 6, 5, 5, 5, 4]::int[]),
    (10, ARRAY[ 6, 6, 5, 5, 5, 4, 4]::int[]),
    (12, ARRAY[ 9, 8, 7, 7, 7, 6, 6]::int[]),
    (42, ARRAY[10, 9, 8, 8, 8, 7, 7]::int[]),
    (60, ARRAY[ 8, 7, 6, 6, 6, 5, 5]::int[]),
    (62, ARRAY[ 9, 9, 8, 8, 8, 7, 7]::int[]),
    (76, ARRAY[10, 9, 8, 8, 8, 7, 6]::int[]),
    (89, ARRAY[34,32,31,30,29,28,27]::int[]),
    (91, ARRAY[32,30,29,28,27,26,25]::int[])
)
INSERT INTO order_items (
  order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
  unit_price, kitchen_station_id, status, quantity, notes,
  sent_at, start_cook_at, ready_at, done_at)
SELECT
  ctx.order_id, ctx.ticket_id, tg.id, tg.code, tg.name, tg.uom_id, tg.uom_code, tg.uom_name,
  0, tg.kitchen_station_id, 'DONE', 1, '__ATC_SEED__',
  now() - (g || ' days')::interval - interval '10 min',
  now() - (g || ' days')::interval,
  now() - (g || ' days')::interval + (eh.d1_to_d7[g]::text || ' min')::interval,
  now() - (g || ' days')::interval + interval '40 min'
FROM context ctx
CROSS JOIN targets tg
CROSS JOIN generate_series(1,7) g
JOIN exact_history eh ON eh.item_id = tg.id;

COMMIT;

-- ---------- Report ----------
SELECT count(*) AS history_rows,
       count(DISTINCT item_id) AS items_covered,
       CASE WHEN count(*) = 63 AND count(DISTINCT item_id) = 9
            THEN 'PASS' ELSE 'FAIL' END AS invariant
FROM order_items
WHERE notes = '__ATC_SEED__';

SELECT i.id, i.name, i.prep_minutes,
       count(*) AS samples,
       percentile_cont(0.5) WITHIN GROUP (
         ORDER BY extract(epoch FROM (oi.ready_at - oi.start_cook_at)) / 60.0
       ) AS median_minutes
FROM order_items oi
JOIN items i ON i.id = oi.item_id
WHERE oi.notes = '__ATC_SEED__'
GROUP BY i.id, i.name, i.prep_minutes
ORDER BY i.id;
