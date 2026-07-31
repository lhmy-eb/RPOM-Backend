-- ============================================================
-- Seed Script: BOM + Stock + DEDUCT History cho AI Lock Suggestion
-- Chạy 1 lần trên database có sẵn demo data
-- ============================================================

BEGIN;

-- ============================================================
-- PHẦN 1: BOM LINES
-- Map món bán → nguyên liệu (Thịt bò, Tôm sú, Rau ăn lẩu)
-- ============================================================

-- Clear existing BOM lines (nếu có)
DELETE FROM bom_lines;

-- ---- Thịt bò (ID 259) — các món dùng thịt bò ----
-- BOM: 1 phần = X gram thịt bò (UoM = 10 = 'g')

-- Phở bò
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(57, 259, 150, 10, true, NOW(), NOW()),  -- Phở bò tái
(58, 259, 150, 10, true, NOW(), NOW()),  -- Phở bò chín
(59, 259, 180, 10, true, NOW(), NOW()),  -- Phở bò tái nạm
(61, 259, 160, 10, true, NOW(), NOW());  -- Phở sốt vang

-- Bún bò
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(62, 259, 150, 10, true, NOW(), NOW());  -- Bún bò Huế

-- Cơm bò
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(43, 259, 200, 10, true, NOW(), NOW()),  -- Cơm bò lúc lắc
(53, 259, 180, 10, true, NOW(), NOW()),  -- Cơm bò xào cải
(75, 259, 180, 10, true, NOW(), NOW()),  -- Mì xào bò
(86, 259, 180, 10, true, NOW(), NOW());  -- Mì udon bò

-- Lẩu bò
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(90, 259, 300, 10, true, NOW(), NOW()),  -- Lẩu bò nhúng giấm
(91, 259, 250, 10, true, NOW(), NOW()),  -- Lẩu riêu cua bắp bò
(102, 259, 250, 10, true, NOW(), NOW()), -- Bò nướng tảng
(108, 259, 200, 10, true, NOW(), NOW()), -- Nầm bò nướng
(117, 259, 180, 10, true, NOW(), NOW()); -- Bò cuộn nấm kim châm

-- Gỏi bò
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(3, 259, 100, 10, true, NOW(), NOW()),   -- Gỏi xoài khô bò
(6, 259, 120, 10, true, NOW(), NOW()),   -- Gỏi bò bóp thấu
(11, 259, 80, 10, true, NOW(), NOW());   -- Nộm bò khô đu đủ

-- ---- Tôm sú (ID 260) — các món dùng tôm ----

-- Hải sản tôm
INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(121, 260, 300, 10, true, NOW(), NOW()), -- Tôm hấp bia
(122, 260, 300, 10, true, NOW(), NOW()), -- Tôm rang me
(123, 260, 300, 10, true, NOW(), NOW()), -- Tôm sú hấp nước dừa
(124, 260, 250, 10, true, NOW(), NOW()), -- Tôm cháy tỏi
(125, 260, 350, 10, true, NOW(), NOW()), -- Tôm hùm nướng phô mai
(126, 260, 250, 10, true, NOW(), NOW()), -- Tôm sốt Thái
(127, 260, 200, 10, true, NOW(), NOW()), -- Tôm chiên bột
(128, 260, 250, 10, true, NOW(), NOW()), -- Tôm rim mặn ngọt
(129, 260, 300, 10, true, NOW(), NOW()), -- Tôm hấp sả
(130, 260, 200, 10, true, NOW(), NOW()), -- Tôm xào rau củ
(131, 260, 300, 10, true, NOW(), NOW()), -- Tôm nướng muối ớt xanh
(132, 260, 250, 10, true, NOW(), NOW()), -- Tôm sốt bơ tỏi
(18, 260, 200, 10, true, NOW(), NOW()),  -- Tôm chiên xù (KV_CHIEN)
(22, 260, 150, 10, true, NOW(), NOW()),  -- Bánh tôm chiên
(27, 260, 100, 10, true, NOW(), NOW()),  -- Gỏi cuốn tôm thịt
(31, 260, 100, 10, true, NOW(), NOW()),  -- Cuốn diếp cá tôm
(36, 260, 80, 10, true, NOW(), NOW()),   -- Cuốn tôm chấy
(2, 260, 100, 10, true, NOW(), NOW()),   -- Gỏi ngó sen tôm thịt
(4, 260, 80, 10, true, NOW(), NOW()),    -- Gỏi đu đủ tôm thịt
(10, 260, 120, 10, true, NOW(), NOW()),  -- Gỏi tôm càng
(50, 260, 150, 10, true, NOW(), NOW()),  -- Cơm tôm rim
(106, 260, 300, 10, true, NOW(), NOW()), -- Tôm nướng muối ớt
(118, 260, 300, 10, true, NOW(), NOW()), -- Tôm sú nướng phô mai
(87, 260, 200, 10, true, NOW(), NOW()),  -- Lẩu Thái tôm yum
(89, 260, 150, 10, true, NOW(), NOW());  -- Lẩu hải sản

-- ---- Rau ăn lẩu (ID 261) — các món lẩu dùng rau ----

INSERT INTO bom_lines (sellable_item_id, material_item_id, quantity, uom_id, is_active, created_at, updated_at)
VALUES
(87, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu Thái tôm yum
(88, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu gà lá é
(89, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu hải sản
(90, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu bò nhúng giấm
(91, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu riêu cua bắp bò
(92, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu cá kèo
(93, 261, 250, 10, true, NOW(), NOW()),  -- Lẩu nấm chay
(94, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu mắm
(95, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu gà ớt hiểm
(96, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu Tứ Xuyên
(97, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu cua đồng
(98, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu dê
(99, 261, 200, 10, true, NOW(), NOW()),  -- Lẩu ếch măng cay
(100, 261, 200, 10, true, NOW(), NOW()), -- Lẩu cá lăng
(163, 261, 250, 10, true, NOW(), NOW()); -- Lẩu nấm chay (MCH)

-- ============================================================
-- PHẦN 2: INITIAL STOCK — Nhập kho nguyên liệu
-- ============================================================

-- ItemStock: tạo row cho 3 nguyên liệu
INSERT INTO item_stocks (item_id, current_qty, reserved_qty, last_movement_at, updated_at)
VALUES
(259, 50.0, 0, NOW(), NOW()),  -- Thịt bò: 50kg
(260, 30.0, 0, NOW(), NOW()),  -- Tôm sú: 30kg
(261, 40.0, 0, NOW(), NOW())   -- Rau ăn lẩu: 40kg
ON CONFLICT (item_id) DO UPDATE SET
    current_qty = EXCLUDED.current_qty,
    updated_at = NOW();

-- StockMovement: STOCK_IN cho 3 nguyên liệu (7 ngày trước)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'STOCK_IN', 50.0, 50.0, 'MANUAL', NULL, 'Nhập kho ban đầu — demo seed', 1, NOW() - INTERVAL '7 days'),
(260, 'STOCK_IN', 30.0, 30.0, 'MANUAL', NULL, 'Nhập kho ban đầu — demo seed', 1, NOW() - INTERVAL '7 days'),
(261, 'STOCK_IN', 40.0, 40.0, 'MANUAL', NULL, 'Nhập kho ban đầu — demo seed', 1, NOW() - INTERVAL '7 days');

-- ============================================================
-- PHẦN 3: DEDUCT HISTORY — 7 ngày order giả lập
-- Mô phỏng: mỗi ngày có 10-20 phần bò, 5-15 phần tôm, 8-12 phần rau
-- ============================================================

-- Tạo DEDUCT movements cho Thịt bò (ID 259) — 7 ngày
-- Ngày 1 (7 ngày trước): 15 phần × 170g avg = 2.55kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -2.55, 47.45, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 1', 1, NOW() - INTERVAL '7 days' + INTERVAL '12 hours');

-- Ngày 2: 18 phần × 170g = 3.06kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -3.06, 44.39, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 2', 1, NOW() - INTERVAL '6 days' + INTERVAL '12 hours');

-- Ngày 3: 12 phần × 170g = 2.04kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -2.04, 42.35, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 3', 1, NOW() - INTERVAL '5 days' + INTERVAL '12 hours');

-- Ngày 4: 20 phần × 170g = 3.4kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -3.40, 38.95, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 4', 1, NOW() - INTERVAL '4 days' + INTERVAL '12 hours');

-- Ngày 5: 16 phần × 170g = 2.72kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -2.72, 36.23, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 5', 1, NOW() - INTERVAL '3 days' + INTERVAL '12 hours');

-- Ngày 6: 22 phần × 170g = 3.74kg (cuối tuần đông)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -3.74, 32.49, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 6 (cuối tuần)', 1, NOW() - INTERVAL '2 days' + INTERVAL '12 hours');

-- Ngày 7: 25 phần × 170g = 4.25kg (cuối tuần đông)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(259, 'DEDUCT', -4.25, 28.24, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 7 (cuối tuần)', 1, NOW() - INTERVAL '1 day' + INTERVAL '12 hours');

-- Tôm sú (ID 260) — 7 ngày, ít hơn bò
-- Ngày 1: 8 phần × 200g = 1.6kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -1.60, 28.40, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 1', 1, NOW() - INTERVAL '7 days' + INTERVAL '13 hours');

-- Ngày 2: 10 phần × 200g = 2.0kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -2.00, 26.40, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 2', 1, NOW() - INTERVAL '6 days' + INTERVAL '13 hours');

-- Ngày 3: 6 phần × 200g = 1.2kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -1.20, 25.20, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 3', 1, NOW() - INTERVAL '5 days' + INTERVAL '13 hours');

-- Ngày 4: 12 phần × 200g = 2.4kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -2.40, 22.80, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 4', 1, NOW() - INTERVAL '4 days' + INTERVAL '13 hours');

-- Ngày 5: 9 phần × 200g = 1.8kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -1.80, 21.00, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 5', 1, NOW() - INTERVAL '3 days' + INTERVAL '13 hours');

-- Ngày 6: 15 phần × 200g = 3.0kg (cuối tuần)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -3.00, 18.00, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 6 (cuối tuần)', 1, NOW() - INTERVAL '2 days' + INTERVAL '13 hours');

-- Ngày 7: 14 phần × 200g = 2.8kg (cuối tuần)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(260, 'DEDUCT', -2.80, 15.20, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 7 (cuối tuần)', 1, NOW() - INTERVAL '1 day' + INTERVAL '13 hours');

-- Rau ăn lẩu (ID 261) — 7 ngày
-- Ngày 1: 5 phần × 200g = 1.0kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -1.00, 39.00, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 1', 1, NOW() - INTERVAL '7 days' + INTERVAL '14 hours');

-- Ngày 2: 6 phần × 200g = 1.2kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -1.20, 37.80, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 2', 1, NOW() - INTERVAL '6 days' + INTERVAL '14 hours');

-- Ngày 3: 4 phần × 200g = 0.8kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -0.80, 37.00, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 3', 1, NOW() - INTERVAL '5 days' + INTERVAL '14 hours');

-- Ngày 4: 7 phần × 200g = 1.4kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -1.40, 35.60, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 4', 1, NOW() - INTERVAL '4 days' + INTERVAL '14 hours');

-- Ngày 5: 5 phần × 200g = 1.0kg
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -1.00, 34.60, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 5', 1, NOW() - INTERVAL '3 days' + INTERVAL '14 hours');

-- Ngày 6: 10 phần × 200g = 2.0kg (cuối tuần)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -2.00, 32.60, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 6 (cuối tuần)', 1, NOW() - INTERVAL '2 days' + INTERVAL '14 hours');

-- Ngày 7: 8 phần × 200g = 1.6kg (cuối tuần)
INSERT INTO stock_movements (item_id, movement_type, qty_in_base, balance_after, reference_type, reference_id, reason, created_by_staff_id, created_at)
VALUES
(261, 'DEDUCT', -1.60, 31.00, 'ORDER_DISH', NULL, 'DEDUCT demo — ngày 7 (cuối tuần)', 1, NOW() - INTERVAL '1 day' + INTERVAL '14 hours');

-- ============================================================
-- PHẦN 4: Update ItemStock với balance cuối cùng
-- ============================================================

UPDATE item_stocks SET current_qty = 28.24, last_movement_at = NOW() - INTERVAL '1 day' + INTERVAL '12 hours', updated_at = NOW() WHERE item_id = 259;
UPDATE item_stocks SET current_qty = 15.20, last_movement_at = NOW() - INTERVAL '1 day' + INTERVAL '13 hours', updated_at = NOW() WHERE item_id = 260;
UPDATE item_stocks SET current_qty = 31.00, last_movement_at = NOW() - INTERVAL '1 day' + INTERVAL '14 hours', updated_at = NOW() WHERE item_id = 261;

COMMIT;

-- ============================================================
-- Verify
-- ============================================================
SELECT 'bom_lines' as tbl, COUNT(*) as cnt FROM bom_lines
UNION ALL SELECT 'item_stocks', COUNT(*) FROM item_stocks
UNION ALL SELECT 'stock_movements', COUNT(*) FROM stock_movements;
