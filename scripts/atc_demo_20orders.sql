-- ATC demo: 20 distinct orders sent to the BN kitchen, one card each.
-- Board sorts by sent_at asc, so order k appears at board position k (order 1 oldest/top … order 20 newest/bottom).
-- Order #15 is given the two fastest BN dishes (Nộm sứa / Gỏi tôm, p=5) so ATC pushes them to the top of the
-- suggestion strip — the point being: click that chip and the board must expand card #15 (far down the list).
-- All other orders get a medium filler dish (p 8–12) so order #15's fast dishes clearly outrank them.
--
-- Prereq: run scripts/atc_demo_seed.sql first (PrepMinutes + cook-time history menu-wide).
-- Run:  docker compose exec -T postgres psql -U postgres -d rpom < scripts/atc_demo_20orders.sql
-- Undo: DELETE FROM order_items WHERE order_id IN (SELECT o.id FROM orders o JOIN tickets t ON t.id=o.ticket_id WHERE t.code LIKE 'D20-%');
--       DELETE FROM orders WHERE ticket_id IN (SELECT id FROM tickets WHERE code LIKE 'D20-%');
--       DELETE FROM tickets WHERE code LIKE 'D20-%';
--       UPDATE config_values SET value='5' WHERE code='kitchen.atc.top_n';

\set ON_ERROR_STOP on
BEGIN;

-- ---- Clean slate: park every existing PENDING dish (both standalone + set-menu components) ----
UPDATE order_items SET status='CANCELLED', cancelled_at=now(), updated_at=now() WHERE status='PENDING';
UPDATE order_item_details d SET status='CANCELLED', updated_at=now()
FROM order_items oi WHERE d.order_item_id=oi.id AND d.status='PENDING';

-- ---- Idempotent re-run: remove a previous D20 batch (children first for FK) ----
DELETE FROM order_items WHERE order_id IN
  (SELECT o.id FROM orders o JOIN tickets t ON t.id=o.ticket_id WHERE t.code LIKE 'D20-%');
DELETE FROM orders WHERE ticket_id IN (SELECT id FROM tickets WHERE code LIKE 'D20-%');
DELETE FROM tickets WHERE code LIKE 'D20-%';

-- ---- 20 tickets + 20 orders (order k sent (21-k) minutes ago) ----
WITH new_tickets AS (
  INSERT INTO tickets (code, table_id, area_id, counter_id, cash_drawer_session_id, shift_id,
                       status, opened_at, created_at, updated_at)
  SELECT 'D20-'||lpad(k::text,2,'0'), k, 1, 1, 16, 1, 'OPEN', now(), now(), now()
  FROM generate_series(1,20) k
  RETURNING id AS ticket_id, code
),
new_orders AS (
  INSERT INTO orders (ticket_id, order_number, status, sent_at, created_by_staff_id, created_at, updated_at)
  SELECT t.ticket_id, 1, 'SENT',
         now() - ((21 - substr(t.code,5)::int) || ' min')::interval,
         1, now(), now()
  FROM new_tickets t
  RETURNING id AS order_id, ticket_id, sent_at
),
-- k for each order, derived from its ticket code
keyed AS (
  SELECT o.order_id, o.ticket_id, o.sent_at, substr(t.code,5)::int AS k
  FROM new_orders o JOIN new_tickets t ON t.ticket_id = o.ticket_id
),
-- 20 distinct medium filler dishes (p 8–12)
fillers AS (
  SELECT row_number() OVER (ORDER BY id) AS rn, id, code, name, base_uom_id, kitchen_station_id
  FROM items WHERE kitchen_station_id=1 AND prep_minutes BETWEEN 8 AND 12
  ORDER BY id LIMIT 20
)
-- one filler per order (k != 15 rely on filler; k = 15 also gets fast dishes below)
INSERT INTO order_items (order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
                         unit_price, kitchen_station_id, status, quantity, notes, sent_at, created_at, updated_at)
SELECT kk.order_id, kk.ticket_id, f.id, f.code, f.name, 3, 'PLATE', 'Đĩa',
       0, 1, 'PENDING', 1, 'D20 filler', kk.sent_at, now(), now()
FROM keyed kk JOIN fillers f ON f.rn = kk.k;

-- ---- Orders #15 and #18: fastest BN dishes so ATC surfaces them at the top of the strip.
--      #15 is inside the first lazy-load page; #18 is BEYOND it — clicking #18's chip exercises
--      the reveal path (page in more cards, then scroll) rather than a card that's already mounted.
INSERT INTO order_items (order_id, ticket_id, item_id, item_code, item_name, uom_id, uom_code, uom_name,
                         unit_price, kitchen_station_id, status, quantity, notes, sent_at, created_at, updated_at)
SELECT o.id, o.ticket_id, i.id, i.code, i.name, 3, 'PLATE', 'Đĩa',
       0, 1, 'PENDING', 1, 'D20 '||t.code||'-fast', o.sent_at, now(), now()
FROM orders o
JOIN tickets t ON t.id = o.ticket_id AND t.code IN ('D20-15', 'D20-18')
JOIN items i ON i.id IN (5, 10);   -- Nộm sứa hoa chuối (p5), Gỏi tôm càng (p5)

-- ---- Widen the strip so we can see well past #15 ----
UPDATE config_values SET value='20', updated_at=now() WHERE code='kitchen.atc.top_n';

COMMIT;

-- Report
SELECT 'orders created' AS metric, count(*) FROM tickets WHERE code LIKE 'D20-%';
SELECT 'PENDING lines (station BN)' AS metric, count(*) FROM order_items oi
  JOIN tickets t ON t.id=oi.ticket_id WHERE t.code LIKE 'D20-%' AND oi.status='PENDING';
SELECT t.code AS order15_check, i.name, i.prep_minutes
FROM order_items oi JOIN tickets t ON t.id=oi.ticket_id JOIN items i ON i.id=oi.item_id
WHERE t.code='D20-15' AND oi.status='PENDING';
