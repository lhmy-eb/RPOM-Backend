-- ATC live-demo queue setup. Run right BEFORE demoing (timing is relative to now()).
-- Re-runnable. Sets up a clean, curated PENDING queue that shows every case on screen.
--   Step A: cancel stale junk PENDING (dev seed >1 day old) so the strip shows only demo data.
--   Step B: (re)insert curated demo lines, marked notes='__ATC_DEMO__', timed relative to now().
--   Step C: pin one demo order (station 1) to show the pin override.
--   Step D: widen top_n so all demo lines show.
--
-- Run:  docker compose exec -T postgres psql -U postgres -d rpom < scripts/atc_demo_scenario.sql
-- Undo: UPDATE config_values SET value='5' WHERE code='kitchen.atc.top_n';
--       DELETE FROM order_items WHERE notes='__ATC_DEMO__';
--       DELETE FROM kitchen_order_pins WHERE order_id=5 AND kitchen_station_id=1;
--       (cancelled junk stays cancelled — it was stale test data.)
--
-- Prerequisite: run scripts/atc_demo_seed.sql first (PrepMinutes + cook history).

\set ON_ERROR_STOP on
BEGIN;

-- ---------- Step A: park stale junk so the demo screen is clean ----------
-- Standalone lines:
UPDATE order_items
SET status='CANCELLED', cancelled_at=now(), updated_at=now()
WHERE status='PENDING'
  AND sent_at < now() - interval '1 day'
  AND notes IS DISTINCT FROM '__ATC_DEMO__';
-- Set-menu components (the handler unions these too — clock off the parent's sent_at):
UPDATE order_item_details d
SET status='CANCELLED', updated_at=now()
FROM order_items oi
WHERE d.order_item_id = oi.id
  AND d.status='PENDING'
  AND oi.sent_at < now() - interval '1 day';

-- ---------- Step B: curated demo lines ----------
DELETE FROM order_items WHERE notes='__ATC_DEMO__';

-- (order_id, ticket_id, item_id, prep-for-comment, minutes_ago, rushed)
-- BN (station 1) main cast on order 1 / ticket 76:
--   Lẩu hải sản p30 sent 12'  → FIFO #1 (oldest), ATC pushes to bottom
--   Cơm gà HN   p8  sent 9'   → already late
--   Nộm sứa     p5  sent 3'   → quick + near due → ATC top of the non-override group
--   Gỏi tôm     p5  sent 1'   → quick, newest
--   Phở gà      p6  sent 5'
--   Lẩu riêu    p28 sent 2'   → slow, newest → ATC bottom
--   Mì xào HS   p8  sent 4'  RUSHED → forced to #1 (rush override)
INSERT INTO order_items
  (order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
   unit_price, kitchen_station_id, status, quantity, is_rushed, notes, sent_at, created_at, updated_at)
SELECT d.order_id, d.ticket_id, i.id, i.code, i.name, 3, 'PLATE', 'Đĩa',
       0, i.kitchen_station_id, 'PENDING', 1, d.rushed, '__ATC_DEMO__',
       now() - (d.mins || ' min')::interval, now(), now()
FROM (VALUES
    (1::bigint, 76::bigint, 89, 12, false),
    (1, 76, 42,  9, false),
    (1, 76,  5,  3, false),
    (1, 76, 10,  1, false),
    (1, 76, 60,  5, false),
    (1, 76, 91,  2, false),
    (1, 76, 76,  4, true )          -- RUSHED
) AS d(order_id, ticket_id, item_id, mins, rushed)
JOIN items i ON i.id = d.item_id;

-- BN pinned order (order 5 / ticket 77): floats above non-rushed by the pin override
INSERT INTO order_items
  (order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
   unit_price, kitchen_station_id, status, quantity, notes, sent_at, created_at, updated_at)
SELECT d.order_id, d.ticket_id, i.id, i.code, i.name, 3, 'PLATE', 'Đĩa',
       0, i.kitchen_station_id, 'PENDING', 1, '__ATC_DEMO__',
       now() - (d.mins || ' min')::interval, now(), now()
FROM (VALUES
    (5::bigint, 77::bigint, 62, 6),
    (5, 77, 12, 7)
) AS d(order_id, ticket_id, item_id, mins)
JOIN items i ON i.id = d.item_id;

-- BL (station 2) fast-station cast on order 1 / ticket 76: all p≈1 → score ≈ 1.0, QUICK
INSERT INTO order_items
  (order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
   unit_price, kitchen_station_id, status, quantity, notes, sent_at, created_at, updated_at)
SELECT d.order_id, d.ticket_id, i.id, i.code, i.name, 3, 'PLATE', 'Đĩa',
       0, i.kitchen_station_id, 'PENDING', 1, '__ATC_DEMO__',
       now() - (d.mins || ' min')::interval, now(), now()
FROM (VALUES
    (1::bigint, 76::bigint, 214, 2),   -- Sprite p1
    (1, 76, 208, 1),                   -- Bia Sapporo p1
    (1, 76, 201, 3)                    -- Bia Saigon Special p2
) AS d(order_id, ticket_id, item_id, mins)
JOIN items i ON i.id = d.item_id;

-- ---------- Step C: pin the demo order 5 for station 1 (BN) ----------
INSERT INTO kitchen_order_pins (kitchen_station_id, order_id, pinned_at, pinned_by_staff_id)
VALUES (1, 5, now(), 1)
ON CONFLICT (kitchen_station_id, order_id) DO UPDATE SET pinned_at = excluded.pinned_at;

-- ---------- Step D: widen top_n so all demo lines show ----------
UPDATE config_values SET value='8', updated_at=now() WHERE code='kitchen.atc.top_n';

COMMIT;

SELECT 'demo PENDING lines' AS metric, kitchen_station_id AS station, count(*) AS n
FROM order_items WHERE notes='__ATC_DEMO__' GROUP BY kitchen_station_id ORDER BY 2;
