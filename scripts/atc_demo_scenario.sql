-- Curated ATC queue for a KDS-only presentation.
-- Run right before presenting because every SentAt is relative to now().
-- Re-runnable on a seeded presentation database; no hard-coded order/ticket IDs.
--
-- Visible KDS data uses real table codes and real menu-item names:
--   T08: Lẩu hải sản (lượt 1), Cơm gà Hải Nam (lượt 2)
--   T09: Nộm sứa hoa chuối (lượt 1), Gỏi tôm càng (lượt 2)
--   T10: Phở gà (lượt 1), Lẩu riêu cua bắp bò (lượt 2)
--   VIP3: Mì xào hải sản, Hối
--   VIP4: Gỏi gà xé phay + Bún bò Huế, Ghim
--
-- Prerequisite: run scripts/atc_demo_seed.sql first.
-- Undo: re-run this script for a fresh queue, or delete tickets whose
--       notes='__ATC_KDS__' on the presentation database.

\set ON_ERROR_STOP on
BEGIN;

-- Fail early instead of silently creating an incomplete KDS queue.
DO $$
BEGIN
  IF (
    SELECT count(*)
    FROM (VALUES
      ('T08', 'Sảnh chính'),
      ('T09', 'Sảnh chính'),
      ('T10', 'Sảnh chính'),
      ('VIP3', 'Khu VIP'),
      ('VIP4', 'Khu VIP')
    ) AS e(table_code, area_name)
    JOIN tables tb ON tb.code = e.table_code AND tb.is_active
    JOIN areas a ON a.id = tb.area_id AND a.name = e.area_name AND a.is_active
    JOIN counters c ON c.id = a.counter_id
                   AND c.name = 'Quầy Trung Tâm'
                   AND c.is_active
  ) <> 5 THEN
    RAISE EXCEPTION 'Required active ATC tables T08, T09, T10, VIP3, VIP4 are missing';
  END IF;

  IF NOT EXISTS (
    SELECT 1
    FROM cash_drawer_sessions cds
    JOIN counters c ON c.id = cds.counter_id
    WHERE c.name = 'Quầy Trung Tâm'
      AND c.is_active
  ) THEN
    RAISE EXCEPTION 'ATC scenario requires a cash drawer session at Quầy Trung Tâm as ticket context';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM kitchen_stations WHERE code = 'BN' AND is_active
  ) THEN
    RAISE EXCEPTION 'Required active kitchen station BN is missing';
  END IF;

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
  ) <> 9 THEN
    RAISE EXCEPTION 'ATC scenario requires the exact nine curated items at station BN';
  END IF;

  IF (
    SELECT count(*) FROM order_items
    WHERE notes = '__ATC_SEED__'
  ) <> 63 THEN
    RAISE EXCEPTION 'Run atc_demo_seed.sql first: expected 63 ATC history rows';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM order_items oi
    JOIN tickets tk ON tk.id = oi.ticket_id
    JOIN kitchen_stations ks ON ks.id = oi.kitchen_station_id
    WHERE ks.code = 'BN'
      AND oi.status IN ('PENDING','PROCESSING','READY')
      AND tk.notes IS DISTINCT FROM '__ATC_KDS__'
  ) THEN
    RAISE EXCEPTION 'BN contains an active operational queue; finish it in OMS/KDS before resetting ATC';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM order_item_details oid
    JOIN order_items oi ON oi.id = oid.order_item_id
    JOIN tickets tk ON tk.id = oi.ticket_id
    JOIN kitchen_stations ks ON ks.id = oid.kitchen_station_id
    WHERE ks.code = 'BN'
      AND oid.status IN ('PENDING','PROCESSING','READY')
      AND tk.notes IS DISTINCT FROM '__ATC_KDS__'
  ) THEN
    RAISE EXCEPTION 'BN contains an active operational Set Menu component; finish it in OMS/KDS before resetting ATC';
  END IF;
END $$;

-- ---------- Step A: remove a previous curated queue ----------
DELETE FROM order_items WHERE notes = '__ATC_DEMO__'; -- compatibility with the old script

DELETE FROM kitchen_order_pins p
USING orders o, tickets t
WHERE p.order_id = o.id
  AND o.ticket_id = t.id
  AND t.notes = '__ATC_KDS__';

DELETE FROM order_items oi
USING tickets t
WHERE oi.ticket_id = t.id
  AND t.notes = '__ATC_KDS__';

DELETE FROM orders o
USING tickets t
WHERE o.ticket_id = t.id
  AND t.notes = '__ATC_KDS__';

DELETE FROM tickets WHERE notes = '__ATC_KDS__';

-- ---------- Step B: create five real-looking open tickets ----------
WITH session_context AS (
  SELECT cds.id AS cash_drawer_session_id, cds.counter_id, cds.shift_id
  FROM cash_drawer_sessions cds
  JOIN counters c ON c.id = cds.counter_id
  WHERE c.name = 'Quầy Trung Tâm'
    AND c.is_active
  ORDER BY (cds.status = 'OPEN') DESC, cds.id DESC
  LIMIT 1
),
ticket_map(table_code, area_name, suffix, guest_count) AS (VALUES
  ('T08',  'Sảnh chính', '91', 4::smallint),
  ('T09',  'Sảnh chính', '92', 4::smallint),
  ('T10',  'Sảnh chính', '93', 6::smallint),
  ('VIP3', 'Khu VIP',    '94', 6::smallint),
  ('VIP4', 'Khu VIP',    '95', 8::smallint)
)
INSERT INTO tickets (
  code, table_id, area_id, counter_id, cash_drawer_session_id, shift_id,
  guest_count, waiter_staff_id, status, opened_at, notes, created_at, updated_at
)
SELECT
  'T-' || to_char(current_date, 'YYYYMMDD') || '-QuầyTrungTâm-' || tm.suffix,
  tb.id, a.id, c.id, sc.cash_drawer_session_id, sc.shift_id,
  tm.guest_count,
  (SELECT id FROM staff_accounts WHERE username = 'order01' LIMIT 1),
  'OPEN', now() - interval '20 min', '__ATC_KDS__', now(), now()
FROM ticket_map tm
JOIN tables tb ON tb.code = tm.table_code AND tb.is_active
JOIN areas a ON a.id = tb.area_id
            AND a.name = tm.area_name
            AND a.is_active
JOIN counters c ON c.id = a.counter_id
               AND c.name = 'Quầy Trung Tâm'
               AND c.is_active
JOIN session_context sc ON sc.counter_id = c.id;

-- ---------- Step C: create eight sent kitchen orders ----------
WITH order_map(table_code, area_name, order_number, minutes_ago) AS (VALUES
  ('T08',  'Sảnh chính', 1::smallint, 12),
  ('T08',  'Sảnh chính', 2::smallint,  9),
  ('VIP4', 'Khu VIP',    1::smallint,  7),
  ('T10',  'Sảnh chính', 1::smallint,  5),
  ('VIP3', 'Khu VIP',    1::smallint,  4),
  ('T09',  'Sảnh chính', 1::smallint,  3),
  ('T10',  'Sảnh chính', 2::smallint,  2),
  ('T09',  'Sảnh chính', 2::smallint,  1)
)
INSERT INTO orders (
  ticket_id, order_number, status, sent_at, created_by_staff_id,
  created_at, updated_at
)
SELECT
  tk.id, om.order_number, 'SENT', now() - (om.minutes_ago || ' min')::interval,
  (SELECT id FROM staff_accounts WHERE username = 'order01' LIMIT 1),
  now(), now()
FROM order_map om
JOIN tables tb ON tb.code = om.table_code AND tb.is_active
JOIN areas a ON a.id = tb.area_id AND a.name = om.area_name AND a.is_active
JOIN counters c ON c.id = a.counter_id
               AND c.name = 'Quầy Trung Tâm'
               AND c.is_active
JOIN tickets tk ON tk.table_id = tb.id
               AND tk.area_id = a.id
               AND tk.counter_id = c.id
               AND tk.notes = '__ATC_KDS__';

-- ---------- Step D: create nine PENDING Bếp Nóng dishes ----------
WITH line_map(table_code, area_name, order_number, item_id, minutes_ago, rushed) AS (VALUES
  ('T08',  'Sảnh chính', 1::smallint, 89, 12, false), -- Lẩu hải sản, oldest
  ('T08',  'Sảnh chính', 2::smallint, 42,  9, false), -- Cơm gà Hải Nam
  ('VIP4', 'Khu VIP',    1::smallint, 12,  7, false), -- Gỏi gà xé phay, pinned order
  ('VIP4', 'Khu VIP',    1::smallint, 62,  6, false), -- Bún bò Huế, pinned order
  ('T10',  'Sảnh chính', 1::smallint, 60,  5, false), -- Phở gà
  ('VIP3', 'Khu VIP',    1::smallint, 76,  4, true ), -- Mì xào hải sản, rushed
  ('T09',  'Sảnh chính', 1::smallint,  5,  3, false), -- Nộm sứa hoa chuối
  ('T10',  'Sảnh chính', 2::smallint, 91,  2, false), -- Lẩu riêu cua bắp bò
  ('T09',  'Sảnh chính', 2::smallint, 10,  1, false)  -- Gỏi tôm càng
)
INSERT INTO order_items (
  order_id, ticket_id, item_id, item_code, item_name,
  uom_id, uom_code, uom_name, unit_price, kitchen_station_id,
  status, quantity, is_rushed, sent_at, created_at, updated_at
)
SELECT
  o.id, tk.id, i.id, i.code, i.name,
  u.id, u.code, u.name, 0, i.kitchen_station_id,
  'PENDING', 1, lm.rushed,
  now() - (lm.minutes_ago || ' min')::interval, now(), now()
FROM line_map lm
JOIN tables tb ON tb.code = lm.table_code AND tb.is_active
JOIN areas a ON a.id = tb.area_id AND a.name = lm.area_name AND a.is_active
JOIN counters c ON c.id = a.counter_id
               AND c.name = 'Quầy Trung Tâm'
               AND c.is_active
JOIN tickets tk ON tk.table_id = tb.id
               AND tk.area_id = a.id
               AND tk.counter_id = c.id
               AND tk.notes = '__ATC_KDS__'
JOIN orders o ON o.ticket_id = tk.id AND o.order_number = lm.order_number
JOIN items i ON i.id = lm.item_id
JOIN kitchen_stations ks ON ks.id = i.kitchen_station_id
                        AND ks.code = 'BN'
JOIN uoms u ON u.id = i.base_uom_id;

-- ---------- Step E: pin VIP4 at Bếp Nóng ----------
INSERT INTO kitchen_order_pins (
  kitchen_station_id, order_id, pinned_at, pinned_by_staff_id
)
SELECT
  ks.id, o.id, now(),
  coalesce(
    (SELECT id FROM staff_accounts WHERE username = 'kitchen01' LIMIT 1),
    (SELECT id FROM staff_accounts ORDER BY id LIMIT 1)
  )
FROM tickets tk
JOIN tables tb ON tb.id = tk.table_id AND tb.code = 'VIP4' AND tb.is_active
JOIN areas a ON a.id = tb.area_id AND a.name = 'Khu VIP' AND a.is_active
JOIN counters c ON c.id = a.counter_id
               AND c.name = 'Quầy Trung Tâm'
               AND c.is_active
JOIN orders o ON o.ticket_id = tk.id AND o.order_number = 1
CROSS JOIN kitchen_stations ks
WHERE tk.notes = '__ATC_KDS__'
  AND tk.area_id = a.id
  AND tk.counter_id = c.id
  AND ks.code = 'BN'
ON CONFLICT (kitchen_station_id, order_id)
DO UPDATE SET pinned_at = excluded.pinned_at,
              pinned_by_staff_id = excluded.pinned_by_staff_id;

-- ---------- Step F: show all eight recommendations ----------
UPDATE config_values
SET value = '8', updated_at = now()
WHERE code = 'kitchen.atc.top_n';

COMMIT;

SELECT tb.code AS table_code, o.order_number, i.name AS item_name,
       oi.status, oi.is_rushed,
       round(extract(epoch FROM (now() - oi.sent_at)) / 60.0, 1) AS minutes_waiting
FROM order_items oi
JOIN orders o ON o.id = oi.order_id
JOIN tickets tk ON tk.id = oi.ticket_id
JOIN tables tb ON tb.id = tk.table_id
JOIN items i ON i.id = oi.item_id
WHERE tk.notes = '__ATC_KDS__'
ORDER BY oi.sent_at;

SELECT count(*) AS pending_rows,
       count(DISTINCT oi.item_id) AS distinct_items,
       count(*) FILTER (WHERE oi.is_rushed) AS rushed_rows,
       CASE WHEN count(*) = 9
                  AND count(DISTINCT oi.item_id) = 9
                  AND count(*) FILTER (WHERE oi.is_rushed) = 1
            THEN 'PASS' ELSE 'FAIL' END AS invariant
FROM order_items oi
JOIN tickets tk ON tk.id = oi.ticket_id
JOIN kitchen_stations ks ON ks.id = oi.kitchen_station_id
WHERE tk.notes = '__ATC_KDS__'
  AND ks.code = 'BN'
  AND oi.status = 'PENDING';

SELECT count(*) AS unmarked_active_bn_details,
       CASE WHEN count(*) = 0 THEN 'PASS' ELSE 'FAIL' END AS invariant
FROM order_item_details oid
JOIN order_items oi ON oi.id = oid.order_item_id
JOIN tickets tk ON tk.id = oi.ticket_id
JOIN kitchen_stations ks ON ks.id = oid.kitchen_station_id
WHERE ks.code = 'BN'
  AND oid.status IN ('PENDING','PROCESSING','READY')
  AND tk.notes IS DISTINCT FROM '__ATC_KDS__';
