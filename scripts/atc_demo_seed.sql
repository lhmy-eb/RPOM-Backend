-- ATC demo seed — re-runnable and deterministic.
--   Part 0: validate the exact curated Bếp Nóng contract and immutable context.
--   Part 1: set the exact PrepMinutes used by the curated Bếp Nóng scenario.
--   Part 2: synthetic cook-time history for the nine curated dishes, seven samples each.
--           Rows marked notes='__ATC_SEED__' for idempotency + cleanup.
--
-- Run:   docker compose exec -T postgres psql -U postgres -d rpom < scripts/atc_demo_seed.sql
-- Undo history:  DELETE FROM order_items WHERE notes='__ATC_SEED__';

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
    SELECT 1 FROM order_items WHERE notes IS DISTINCT FROM '__ATC_SEED__'
  ) THEN
    RAISE EXCEPTION 'ATC seed requires one existing order_item as immutable order/ticket/UOM context';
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

-- ---------- Part 2: synthetic cook-time history (curated only) ----------
DELETE FROM order_items WHERE notes = '__ATC_SEED__';

WITH tmpl AS (
  SELECT order_id, ticket_id, uom_id, uom_code, uom_name, unit_price
  FROM order_items WHERE notes IS DISTINCT FROM '__ATC_SEED__' ORDER BY id LIMIT 1
),
targets AS (
  SELECT i.id, i.code, i.name, i.kitchen_station_id, i.prep_minutes
  FROM (VALUES
    (5),(10),(12),(42),(60),(62),(76),(89),(91)
  ) AS e(item_id)
  JOIN items i ON i.id = e.item_id
  JOIN kitchen_stations ks ON ks.id = i.kitchen_station_id AND ks.code = 'BN'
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
  t.order_id, t.ticket_id, tg.id, tg.code, tg.name, t.uom_id, t.uom_code, t.uom_name,
  t.unit_price, tg.kitchen_station_id, 'DONE', 1, '__ATC_SEED__',
  now() - (g || ' days')::interval - interval '10 min',
  now() - (g || ' days')::interval,
  now() - (g || ' days')::interval + (eh.d1_to_d7[g]::text || ' min')::interval,
  now() - (g || ' days')::interval + interval '40 min'
FROM tmpl t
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
