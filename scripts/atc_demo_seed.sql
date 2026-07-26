-- ATC demo seed — NON-DESTRUCTIVE. Safe to run anytime, idempotent.
--   Part 1: backfill PrepMinutes per main-category leaf, ONLY where currently NULL
--           (never overwrites a hand-set value). Deterministic spread within range.
--   Part 2: synthetic cook-time history (start_cook_at/ready_at) for EVERY kitchen-routed
--           dish, ~7 samples each, so the estimator's median branch is active menu-wide.
--           Durations centre on each item's PrepMinutes with ±30% noise → median ≈ PrepMinutes.
--           Rows marked notes='__ATC_SEED__' for idempotency + cleanup.
--
-- Run:   docker compose exec -T postgres psql -U postgres -d rpom < scripts/atc_demo_seed.sql
-- Undo history:  DELETE FROM order_items WHERE notes='__ATC_SEED__';

\set ON_ERROR_STOP on
BEGIN;

-- ---------- Part 1: PrepMinutes backfill ----------
WITH ranges(cat_id, lo, hi) AS (VALUES
  (24,1,2),(25,1,2),(26,3,5),(27,3,6),(21,3,6),(22,3,6),(6,4,7),
  (4,5,9),(9,6,10),(19,7,12),(10,7,11),(8,8,13),(15,10,16),(5,10,16),
  (13,12,20),(17,12,18),(16,15,25),(12,20,30)
)
UPDATE items i
SET prep_minutes = r.lo + ((i.id::bigint * 2654435761) % (r.hi - r.lo + 1))::int,
    updated_at = now()
FROM item_categories ic
JOIN ranges r ON r.cat_id = ic.category_id
WHERE ic.item_id = i.id AND ic.is_main = true
  AND i.prep_minutes IS NULL;

-- ---------- Part 2: synthetic cook-time history (menu-wide) ----------
DELETE FROM order_items WHERE notes = '__ATC_SEED__';

WITH tmpl AS (
  SELECT order_id, ticket_id, uom_id, uom_code, uom_name, unit_price
  FROM order_items WHERE notes IS DISTINCT FROM '__ATC_SEED__' ORDER BY id LIMIT 1
),
targets AS (   -- every kitchen-routed dish that has a prep budget
  SELECT i.id, i.code, i.name, i.kitchen_station_id, i.prep_minutes
  FROM items i
  WHERE i.kitchen_station_id IS NOT NULL AND i.prep_minutes IS NOT NULL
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
  -- duration = prep × (0.7 .. 1.3), deterministic per (item,sample) → median ≈ prep
  now() - (g || ' days')::interval
    + (greatest(1, round(tg.prep_minutes * (0.7 + 0.6 * (((tg.id * 7 + g * 13) % 100) / 100.0))))::text || ' min')::interval,
  now() - (g || ' days')::interval + interval '40 min'
FROM tmpl t, targets tg, generate_series(1,7) g;

COMMIT;

-- ---------- Report ----------
SELECT 'items with PrepMinutes'  AS metric, count(*) FILTER (WHERE prep_minutes IS NOT NULL) AS n,
       count(*) FILTER (WHERE prep_minutes IS NULL) AS still_null FROM items;
SELECT 'synthetic history rows'  AS metric, count(*) AS n, count(DISTINCT item_id) AS items_covered
FROM order_items WHERE notes = '__ATC_SEED__';
SELECT 'items with >=5 samples (median branch active)' AS metric, count(*) AS n FROM (
  SELECT item_id FROM order_items WHERE start_cook_at IS NOT NULL AND ready_at IS NOT NULL
  GROUP BY item_id HAVING count(*) >= 5) s;
