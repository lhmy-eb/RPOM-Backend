namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>
///     Single immutable source for the restaurant presentation baseline. Values are deliberately
///     explicit: the production presentation must never depend on random data or generated prices.
/// </summary>
public static class PresentationSeedCatalog
{
    public sealed record StationSpec(string Code, string Name, string Description, short DisplayOrder);

    public sealed record TableSpec(string Code, int SeatCount);

    public sealed record AreaSpec(
        string Name,
        string Description,
        short DisplayOrder,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent,
        IReadOnlyList<TableSpec> Tables);

    public sealed record CounterSpec(
        string Name,
        string Note,
        short DisplayOrder,
        IReadOnlyList<AreaSpec> Areas);

    public sealed record SellableItemSpec(
        int Id,
        string Code,
        string Name,
        string CategoryCode,
        string UomCode,
        decimal VatPercent,
        string? StationCode,
        int PrepMinutes,
        bool IsStockable,
        bool HasRecipe,
        decimal Price);

    public sealed record MaterialSpec(
        string Code,
        string Name,
        string CategoryCode,
        string BaseUomCode,
        decimal OpeningQuantity,
        decimal LowStockThreshold);

    public sealed record BomSpec(
        string SellableItemCode,
        string MaterialCode,
        decimal Quantity,
        string UomCode);

    public sealed record DirectStockSpec(string ItemCode, decimal OpeningQuantity, decimal LowStockThreshold);

    public static readonly IReadOnlySet<int> AtcItemIds =
        new HashSet<int> { 5, 10, 12, 42, 60, 62, 76, 89, 91 };

    public static readonly IReadOnlyList<StationSpec> Stations =
    [
        new("BN", "Bếp Nóng", "Bếp dành riêng cho kịch bản đề xuất nấu món ATC", 1),
        new("BN2", "Bếp Nóng 2", "Bếp xử lý các luồng vận hành bán hàng", 2),
        new("BL", "Bếp Lạnh", "Bếp xử lý món nguội, tráng miệng và đồ uống", 3)
    ];

    public static readonly IReadOnlyList<CounterSpec> Counters =
    [
        new("Quầy Trung Tâm", "Quầy phục vụ khu vực trung tâm nhà hàng", 1,
        [
            new("Sảnh chính", "Khu vực phục vụ khách phổ thông", 1, 0m, 0m,
                Tables("T", 1, 10, 4)),
            new("Khu VIP", "Khu vực phòng VIP có phí phục vụ", 2, 5m, 8m,
                Tables("VIP", 1, 4, 6))
        ]),
        new("Quầy Sân Vườn", "Quầy phục vụ khu sân vườn và phòng riêng", 2,
        [
            new("Khu Sân Vườn", "Khu vực ngoài trời", 1, 0m, 0m,
                Tables("SV", 1, 5, 4)),
            new("Phòng Riêng", "Khu vực phòng riêng có phí phục vụ", 2, 10m, 8m,
                Tables("PR", 1, 4, 6))
        ])
    ];

    public static readonly IReadOnlyList<SellableItemSpec> SellableItems =
    [
        // Fixed ATC and operational IDs retained from the historical demo contract.
        new(5, "KV_GOI_005", "Nộm sứa hoa chuối", "KV_GOI", "dia", 8m, "BN", 5, false, true, 99_000m),
        new(10, "KV_GOI_010", "Gỏi tôm càng", "KV_GOI", "dia", 8m, "BN", 5, false, true, 139_000m),
        new(12, "KV_GOI_012", "Gỏi gà xé phay", "KV_GOI", "dia", 8m, "BN", 5, false, true, 89_000m),
        new(13, "KV_CHIEN_013", "Chả giò rế", "KV_CHIEN", "dia", 8m, "BN2", 8, false, true, 69_000m),
        new(17, "KV_CHIEN_017", "Mực chiên giòn", "KV_CHIEN", "dia", 8m, "BN2", 8, false, true, 109_000m),
        new(37, "MC_COM_037", "Cơm gà xối mỡ", "MC_COM", "phan", 8m, "BN2", 15, false, true, 79_000m),
        new(42, "MC_COM_042", "Cơm gà Hải Nam", "MC_COM", "phan", 8m, "BN", 15, false, true, 89_000m),
        new(57, "MC_PHO_057", "Phở bò tái", "MC_PHO", "to", 8m, "BN2", 12, false, true, 79_000m),
        new(60, "MC_PHO_060", "Phở gà", "MC_PHO", "to", 8m, "BN", 12, false, true, 75_000m),
        new(62, "MC_PHO_062", "Bún bò Huế", "MC_PHO", "to", 8m, "BN", 12, false, true, 85_000m),
        new(63, "MC_PHO_063", "Bún chả Hà Nội", "MC_PHO", "to", 8m, "BN2", 12, false, true, 89_000m),
        new(76, "MC_MI_076", "Mì xào hải sản", "MC_MI", "to", 8m, "BN", 10, false, true, 109_000m),
        new(89, "LN_LAU_089", "Lẩu hải sản", "LN_LAU", "phan", 8m, "BN", 25, false, true, 399_000m),
        new(91, "LN_LAU_091", "Lẩu riêu cua bắp bò", "LN_LAU", "phan", 8m, "BN", 25, false, true, 429_000m),

        // Eight categories × five additional items.
        new(101, "KV_GOI_101", "Gỏi ngó sen tôm thịt", "KV_GOI", "dia", 8m, "BL", 8, false, true, 109_000m),
        new(102, "KV_GOI_102", "Gỏi xoài khô bò", "KV_GOI", "dia", 8m, "BL", 8, false, true, 89_000m),
        new(103, "KV_GOI_103", "Gỏi bò bóp thấu", "KV_GOI", "dia", 8m, "BL", 8, false, true, 119_000m),
        new(104, "KV_GOI_104", "Nộm rau muống tai heo", "KV_GOI", "dia", 8m, "BL", 8, false, true, 89_000m),
        new(105, "KV_GOI_105", "Gỏi mực chua cay", "KV_GOI", "dia", 8m, "BL", 8, false, true, 119_000m),
        new(106, "KV_CHIEN_106", "Khoai tây chiên", "KV_CHIEN", "dia", 8m, "BN2", 8, false, true, 49_000m),
        new(107, "KV_CHIEN_107", "Nem chua rán", "KV_CHIEN", "dia", 8m, "BN2", 10, false, true, 69_000m),
        new(108, "KV_CHIEN_108", "Cánh gà chiên mắm", "KV_CHIEN", "dia", 8m, "BN2", 15, false, true, 89_000m),
        new(109, "KV_CHIEN_109", "Tôm chiên xù", "KV_CHIEN", "dia", 8m, "BN2", 12, false, true, 119_000m),
        new(110, "KV_CHIEN_110", "Đậu hũ chiên sả", "KV_CHIEN", "dia", 8m, "BN2", 10, false, true, 59_000m),
        new(111, "MC_COM_111", "Cơm sườn bì chả", "MC_COM", "phan", 8m, "BN2", 15, false, true, 89_000m),
        new(112, "MC_COM_112", "Cơm tấm sườn nướng", "MC_COM", "phan", 8m, "BN2", 15, false, true, 85_000m),
        new(113, "MC_COM_113", "Cơm chiên Dương Châu", "MC_COM", "phan", 8m, "BN2", 12, false, true, 79_000m),
        new(114, "MC_COM_114", "Cơm chiên hải sản", "MC_COM", "phan", 8m, "BN2", 15, false, true, 99_000m),
        new(115, "MC_COM_115", "Cơm bò lúc lắc", "MC_COM", "phan", 8m, "BN2", 15, false, true, 109_000m),
        new(116, "MC_PHO_116", "Phở bò chín", "MC_PHO", "to", 8m, "BN2", 12, false, true, 79_000m),
        new(117, "MC_PHO_117", "Phở bò tái nạm", "MC_PHO", "to", 8m, "BN2", 12, false, true, 85_000m),
        new(118, "MC_PHO_118", "Bún riêu cua", "MC_PHO", "to", 8m, "BN2", 15, false, true, 75_000m),
        new(119, "MC_PHO_119", "Bún thịt nướng", "MC_PHO", "to", 8m, "BN2", 15, false, true, 89_000m),
        new(120, "MC_PHO_120", "Hủ tiếu Nam Vang", "MC_PHO", "to", 8m, "BN2", 15, false, true, 95_000m),
        new(121, "MC_MI_121", "Mì xào bò", "MC_MI", "to", 8m, "BN2", 12, false, true, 89_000m),
        new(122, "MC_MI_122", "Mì Quảng", "MC_MI", "to", 8m, "BN2", 15, false, true, 95_000m),
        new(123, "MC_MI_123", "Miến xào cua", "MC_MI", "to", 8m, "BN2", 15, false, true, 119_000m),
        new(124, "MC_MI_124", "Mì vịt tiềm", "MC_MI", "to", 8m, "BN2", 20, false, true, 109_000m),
        new(125, "MC_MI_125", "Mì hoành thánh", "MC_MI", "to", 8m, "BN2", 15, false, true, 95_000m),
        new(126, "LN_LAU_126", "Lẩu Thái tom yum", "LN_LAU", "phan", 8m, "BN2", 25, false, true, 399_000m),
        new(127, "LN_LAU_127", "Lẩu gà lá é", "LN_LAU", "phan", 8m, "BN2", 25, false, true, 359_000m),
        new(128, "LN_LAU_128", "Lẩu bò nhúng giấm", "LN_LAU", "phan", 8m, "BN2", 25, false, true, 389_000m),
        new(129, "LN_LAU_129", "Lẩu nấm chay", "LN_LAU", "phan", 8m, "BN2", 25, false, true, 329_000m),
        new(130, "LN_LAU_130", "Lẩu cá kèo", "LN_LAU", "phan", 8m, "BN2", 25, false, true, 379_000m),
        new(131, "DOUONG_NGOT_131", "7Up lon", "DOUONG_NGOT", "lon", 10m, "BL", 1, true, false, 20_000m),
        new(132, "DOUONG_NGOT_132", "Sprite lon", "DOUONG_NGOT", "lon", 10m, "BL", 1, true, false, 20_000m),
        new(133, "DOUONG_NGOT_133", "Fanta cam lon", "DOUONG_NGOT", "lon", 10m, "BL", 1, true, false, 20_000m),
        new(134, "DOUONG_NGOT_134", "Lavie chai 500ml", "DOUONG_NGOT", "chai", 10m, "BL", 1, true, false, 15_000m),
        new(135, "DOUONG_NGOT_135", "Aquafina chai 500ml", "DOUONG_NGOT", "chai", 10m, "BL", 1, true, false, 15_000m),
        new(136, "TM_TRANGMIENG_136", "Bánh flan", "TM_TRANGMIENG", "phan", 8m, "BL", 5, false, true, 35_000m),
        new(137, "TM_TRANGMIENG_137", "Rau câu dừa", "TM_TRANGMIENG", "phan", 8m, "BL", 5, false, true, 39_000m),
        new(138, "TM_TRANGMIENG_138", "Panna cotta chanh dây", "TM_TRANGMIENG", "phan", 8m, "BL", 8, false, true, 49_000m),
        new(139, "TM_TRANGMIENG_139", "Chè khúc bạch", "TM_TRANGMIENG", "ly", 8m, "BL", 8, false, true, 45_000m),
        new(140, "TM_TRANGMIENG_140", "Sữa chua nếp cẩm", "TM_TRANGMIENG", "ly", 8m, "BL", 5, false, true, 39_000m),

        // Support items used by the live Set Menu configuration flow.
        new(141, "DOUONG_NGOT_141", "Coca-Cola lon", "DOUONG_NGOT", "lon", 10m, "BL", 1, true, false, 20_000m),
        new(142, "DOUONG_NGOT_142", "Pepsi lon", "DOUONG_NGOT", "lon", 10m, "BL", 1, true, false, 20_000m),
        new(143, "CB_TRUA_VAN_PHONG", "Set cơm trưa văn phòng", "CB_SET", "suat", 8m, null, 1, false, false, 149_000m)
    ];

    public static readonly IReadOnlyList<MaterialSpec> Materials =
    [
        // Meat and poultry.
        Kg("NVL_THIT_GA", "Thịt gà", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_DUI_GA", "Đùi gà", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_CANH_GA", "Cánh gà", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_THIT_VIT", "Thịt vịt", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_THIT_BO_THAN", "Thịt bò thăn", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_BAP_BO", "Bắp bò", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_NAM_BO", "Nạm bò", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_THIT_VAI_HEO", "Thịt vai heo", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_THIT_HEO_XAY", "Thịt heo xay", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_GIO_HEO", "Giò heo", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_SUON_HEO", "Sườn heo", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_BI_HEO", "Bì heo", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_TAI_HEO", "Tai heo", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_KHO_BO", "Khô bò", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_NEM_CHUA", "Nem chua", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_CHA_TRUNG", "Chả trứng", "NVL_THIT_GIA_CAM", 15m),
        Kg("NVL_LAP_XUONG", "Lạp xưởng", "NVL_THIT_GIA_CAM", 15m),

        // Seafood.
        Kg("NVL_SUA_SO_CHE", "Sứa sơ chế", "NVL_HAI_SAN", 12m),
        Kg("NVL_TOM_CANG", "Tôm càng", "NVL_HAI_SAN", 12m),
        Kg("NVL_TOM_SU", "Tôm sú", "NVL_HAI_SAN", 12m),
        Kg("NVL_MUC_ONG", "Mực ống", "NVL_HAI_SAN", 12m),
        Kg("NVL_CA_PHI_LE", "Cá phi lê", "NVL_HAI_SAN", 12m),
        Kg("NVL_RIEU_CUA", "Riêu cua", "NVL_HAI_SAN", 12m),
        Kg("NVL_THIT_CUA", "Thịt cua", "NVL_HAI_SAN", 12m),
        Kg("NVL_CA_KEO", "Cá kèo", "NVL_HAI_SAN", 12m),

        // Vegetables, herbs and prepared plant ingredients.
        Kg("NVL_HOA_CHUOI", "Hoa chuối", "NVL_RAU_CU", 10m),
        Kg("NVL_CA_ROT", "Cà rốt", "NVL_RAU_CU", 10m),
        Kg("NVL_DAU_PHONG", "Đậu phộng", "NVL_RAU_CU", 8m),
        Kg("NVL_NGO_SEN", "Ngó sen", "NVL_RAU_CU", 10m),
        Kg("NVL_RAU_THOM", "Rau thơm", "NVL_RAU_CU", 10m),
        Kg("NVL_BAP_CAI", "Bắp cải", "NVL_RAU_CU", 10m),
        Kg("NVL_HANH_TAY", "Hành tây", "NVL_RAU_CU", 10m),
        Kg("NVL_GUNG", "Gừng", "NVL_RAU_CU", 8m),
        Kg("NVL_DUA_LEO", "Dưa leo", "NVL_RAU_CU", 10m),
        Kg("NVL_RAU_CU_THAP_CAM", "Rau củ thập cẩm", "NVL_RAU_CU", 10m),
        Kg("NVL_NAM_TUOI", "Nấm tươi", "NVL_RAU_CU", 10m),
        Kg("NVL_RAU_AN_LAU", "Rau ăn lẩu", "NVL_RAU_CU", 10m),
        Kg("NVL_DAU_HU", "Đậu hũ", "NVL_RAU_CU", 10m),
        Kg("NVL_CA_CHUA", "Cà chua", "NVL_RAU_CU", 10m),
        Kg("NVL_XOAI_XANH", "Xoài xanh", "NVL_RAU_CU", 10m),
        Kg("NVL_RAU_MUONG", "Rau muống", "NVL_RAU_CU", 10m),
        Kg("NVL_KHOAI_MON", "Khoai môn", "NVL_RAU_CU", 10m),
        Kg("NVL_KHOAI_TAY", "Khoai tây", "NVL_RAU_CU", 10m),
        Kg("NVL_TOI", "Tỏi", "NVL_RAU_CU", 8m),
        Kg("NVL_DAU_HA_LAN", "Đậu Hà Lan", "NVL_RAU_CU", 10m),
        Kg("NVL_OT_CHUONG", "Ớt chuông", "NVL_RAU_CU", 10m),
        Kg("NVL_RAU_SONG", "Rau sống", "NVL_RAU_CU", 10m),
        Kg("NVL_CAI_THIA", "Cải thìa", "NVL_RAU_CU", 10m),
        Kg("NVL_LA_E", "Lá é", "NVL_RAU_CU", 10m),
        Kg("NVL_SA", "Sả", "NVL_RAU_CU", 8m),

        // Rice, noodles and dry kitchen staples.
        Kg("NVL_GAO_JASMINE", "Gạo thơm Jasmine", "NVL_TINH_BOT", 20m),
        Kg("NVL_GAO_TAM", "Gạo tấm", "NVL_TINH_BOT", 20m),
        Kg("NVL_BANH_PHO_TUOI", "Bánh phở tươi", "NVL_TINH_BOT", 20m),
        Kg("NVL_BUN_TUOI", "Bún tươi", "NVL_TINH_BOT", 20m),
        Kg("NVL_MI_TRUNG", "Mì trứng", "NVL_TINH_BOT", 20m),
        Kg("NVL_HU_TIEU", "Hủ tiếu", "NVL_TINH_BOT", 20m),
        Kg("NVL_MI_QUANG", "Mì Quảng", "NVL_TINH_BOT", 20m),
        Kg("NVL_MIEN_DONG", "Miến dong", "NVL_TINH_BOT", 20m),
        Kg("NVL_HOANH_THANH", "Hoành thánh", "NVL_TINH_BOT", 20m),
        Kg("NVL_BANH_TRANG_RE", "Bánh tráng rế", "NVL_TINH_BOT", 8m),
        Kg("NVL_BOT_CHIEN_GION", "Bột chiên giòn", "NVL_TINH_BOT", 8m),

        // Sauces and cooking liquids.
        Litre("NVL_NUOC_TRON_GOI", "Nước trộn gỏi", "NVL_GIA_VI", 10m),
        Litre("NVL_DAU_AN", "Dầu ăn", "NVL_GIA_VI", 10m),
        Litre("NVL_TUONG_OT", "Tương ớt", "NVL_GIA_VI", 10m),
        Litre("NVL_NUOC_TUONG", "Nước tương", "NVL_GIA_VI", 10m),
        Litre("NVL_NUOC_MAM_PHA", "Nước mắm pha", "NVL_GIA_VI", 10m),

        // Broths.
        Litre("NVL_NUOC_DUNG_GA", "Nước dùng gà", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_DUNG_BO", "Nước dùng bò", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_DUNG_HEO", "Nước dùng heo", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_DUNG_VIT", "Nước dùng vịt", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_DUNG_RIEU", "Nước dùng riêu", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_HAI_SAN", "Nước lẩu hải sản", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_RIEU", "Nước lẩu riêu", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_TOM_YUM", "Nước lẩu tom yum", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_GA_LA_E", "Nước lẩu gà lá é", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_NHUNG_GIAM", "Nước lẩu nhúng giấm", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_NAM", "Nước lẩu nấm", "NVL_NUOC_DUNG", 30m),
        Litre("NVL_NUOC_LAU_CA_KEO", "Nước lẩu cá kèo", "NVL_NUOC_DUNG", 30m),

        // Dessert materials.
        new("NVL_TRUNG_GA", "Trứng gà", "NVL_TRANG_MIENG", "qua", 200m, 40m),
        Litre("NVL_SUA_TUOI", "Sữa tươi", "NVL_TRANG_MIENG", 10m),
        Litre("NVL_SUA_DAC", "Sữa đặc", "NVL_TRANG_MIENG", 10m),
        Kg("NVL_DUONG", "Đường", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_BOT_RAU_CAU", "Bột rau câu", "NVL_TRANG_MIENG", 8m),
        Litre("NVL_NUOC_COT_DUA", "Nước cốt dừa", "NVL_TRANG_MIENG", 10m),
        Litre("NVL_KEM_SUA", "Kem sữa", "NVL_TRANG_MIENG", 10m),
        Kg("NVL_CHANH_DAY", "Chanh dây", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_GELATIN", "Gelatin", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_HANH_NHAN", "Hạnh nhân", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_TRAI_VAI", "Trái vải", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_SUA_CHUA", "Sữa chua", "NVL_TRANG_MIENG", 8m),
        Kg("NVL_NEP_CAM", "Nếp cẩm", "NVL_TRANG_MIENG", 8m),

        // Isolated material for the live inventory conversion flow.
        new("NVL_GAO_ST25", "Gạo ST25", "NVL_KHO_DEMO", "kg", 10m, 2m)
    ];

    public static readonly IReadOnlyList<DirectStockSpec> DirectStockItems =
    [
        new("DOUONG_NGOT_131", 48m, 9.6m),
        new("DOUONG_NGOT_132", 48m, 9.6m),
        new("DOUONG_NGOT_133", 48m, 9.6m),
        new("DOUONG_NGOT_134", 48m, 9.6m),
        new("DOUONG_NGOT_135", 48m, 9.6m),
        new("DOUONG_NGOT_141", 48m, 9.6m),
        new("DOUONG_NGOT_142", 48m, 9.6m)
    ];

    public static readonly IReadOnlyList<BomSpec> BomLines = BuildBomLines();

    private static IReadOnlyList<TableSpec> Tables(string prefix, int first, int count, int seats)
    {
        return Enumerable.Range(first, count)
            .Select(i => new TableSpec(
                prefix == "VIP" ? $"VIP{i}" : $"{prefix}{i:D2}",
                seats))
            .ToArray();
    }

    private static MaterialSpec Kg(string code, string name, string category, decimal opening) =>
        new(code, name, category, "kg", opening, opening * 0.2m);

    private static MaterialSpec Litre(string code, string name, string category, decimal opening) =>
        new(code, name, category, "l", opening, opening * 0.2m);

    private static IReadOnlyList<BomSpec> BuildBomLines()
    {
        var rows = new List<BomSpec>();

        Add(rows, "KV_GOI_005", ("NVL_SUA_SO_CHE", 120m, "g"), ("NVL_HOA_CHUOI", 100m, "g"),
            ("NVL_CA_ROT", 30m, "g"), ("NVL_DAU_PHONG", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_010", ("NVL_TOM_CANG", 180m, "g"), ("NVL_NGO_SEN", 80m, "g"),
            ("NVL_CA_ROT", 30m, "g"), ("NVL_RAU_THOM", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_012", ("NVL_THIT_GA", 150m, "g"), ("NVL_BAP_CAI", 100m, "g"),
            ("NVL_HANH_TAY", 30m, "g"), ("NVL_RAU_THOM", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_CHIEN_013", ("NVL_BANH_TRANG_RE", 80m, "g"), ("NVL_THIT_HEO_XAY", 100m, "g"),
            ("NVL_TOM_SU", 50m, "g"), ("NVL_KHOAI_MON", 40m, "g"), ("NVL_DAU_AN", 30m, "ml"));
        Add(rows, "KV_CHIEN_017", ("NVL_MUC_ONG", 180m, "g"), ("NVL_BOT_CHIEN_GION", 60m, "g"),
            ("NVL_DAU_AN", 40m, "ml"), ("NVL_TUONG_OT", 20m, "ml"));
        Add(rows, "MC_COM_037", ("NVL_GAO_JASMINE", 150m, "g"), ("NVL_DUI_GA", 280m, "g"),
            ("NVL_DAU_AN", 30m, "ml"), ("NVL_NUOC_TUONG", 20m, "ml"), ("NVL_DUA_LEO", 50m, "g"));
        Add(rows, "MC_COM_042", ("NVL_GAO_JASMINE", 150m, "g"), ("NVL_THIT_GA", 250m, "g"),
            ("NVL_NUOC_DUNG_GA", 250m, "ml"), ("NVL_GUNG", 10m, "g"), ("NVL_DUA_LEO", 50m, "g"));
        Add(rows, "MC_PHO_057", ("NVL_BANH_PHO_TUOI", 200m, "g"), ("NVL_THIT_BO_THAN", 120m, "g"),
            ("NVL_NUOC_DUNG_BO", 500m, "ml"), ("NVL_HANH_TAY", 20m, "g"), ("NVL_RAU_THOM", 20m, "g"));
        Add(rows, "MC_PHO_060", ("NVL_BANH_PHO_TUOI", 200m, "g"), ("NVL_THIT_GA", 120m, "g"),
            ("NVL_NUOC_DUNG_GA", 500m, "ml"), ("NVL_HANH_TAY", 20m, "g"), ("NVL_RAU_THOM", 20m, "g"));
        Add(rows, "MC_PHO_062", ("NVL_BUN_TUOI", 220m, "g"), ("NVL_BAP_BO", 100m, "g"),
            ("NVL_GIO_HEO", 100m, "g"), ("NVL_NUOC_DUNG_BO", 500m, "ml"), ("NVL_SA", 15m, "g"));
        Add(rows, "MC_PHO_063", ("NVL_BUN_TUOI", 220m, "g"), ("NVL_THIT_VAI_HEO", 150m, "g"),
            ("NVL_THIT_HEO_XAY", 80m, "g"), ("NVL_NUOC_MAM_PHA", 40m, "ml"), ("NVL_RAU_SONG", 70m, "g"));
        Add(rows, "MC_MI_076", ("NVL_MI_TRUNG", 180m, "g"), ("NVL_TOM_SU", 70m, "g"),
            ("NVL_MUC_ONG", 70m, "g"), ("NVL_RAU_CU_THAP_CAM", 80m, "g"), ("NVL_DAU_AN", 20m, "ml"));
        Add(rows, "LN_LAU_089", ("NVL_TOM_SU", 150m, "g"), ("NVL_MUC_ONG", 150m, "g"),
            ("NVL_CA_PHI_LE", 150m, "g"), ("NVL_NAM_TUOI", 100m, "g"),
            ("NVL_NUOC_LAU_HAI_SAN", 1.2m, "l"), ("NVL_RAU_AN_LAU", 300m, "g"));
        Add(rows, "LN_LAU_091", ("NVL_BAP_BO", 200m, "g"), ("NVL_RIEU_CUA", 150m, "g"),
            ("NVL_DAU_HU", 150m, "g"), ("NVL_CA_CHUA", 100m, "g"),
            ("NVL_NUOC_LAU_RIEU", 1.2m, "l"), ("NVL_RAU_AN_LAU", 300m, "g"));

        Add(rows, "KV_GOI_101", ("NVL_NGO_SEN", 100m, "g"), ("NVL_TOM_SU", 70m, "g"),
            ("NVL_THIT_VAI_HEO", 70m, "g"), ("NVL_CA_ROT", 30m, "g"),
            ("NVL_RAU_THOM", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_102", ("NVL_XOAI_XANH", 120m, "g"), ("NVL_KHO_BO", 60m, "g"),
            ("NVL_CA_ROT", 20m, "g"), ("NVL_DAU_PHONG", 20m, "g"),
            ("NVL_RAU_THOM", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_103", ("NVL_THIT_BO_THAN", 120m, "g"), ("NVL_HANH_TAY", 50m, "g"),
            ("NVL_CA_ROT", 30m, "g"), ("NVL_RAU_THOM", 20m, "g"),
            ("NVL_DAU_PHONG", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_104", ("NVL_RAU_MUONG", 120m, "g"), ("NVL_TAI_HEO", 100m, "g"),
            ("NVL_CA_ROT", 30m, "g"), ("NVL_DAU_PHONG", 20m, "g"), ("NVL_NUOC_TRON_GOI", 30m, "ml"));
        Add(rows, "KV_GOI_105", ("NVL_MUC_ONG", 150m, "g"), ("NVL_HANH_TAY", 40m, "g"),
            ("NVL_CA_ROT", 30m, "g"), ("NVL_RAU_THOM", 20m, "g"), ("NVL_NUOC_TRON_GOI", 35m, "ml"));

        Add(rows, "KV_CHIEN_106", ("NVL_KHOAI_TAY", 250m, "g"), ("NVL_DAU_AN", 40m, "ml"));
        Add(rows, "KV_CHIEN_107", ("NVL_NEM_CHUA", 200m, "g"), ("NVL_DAU_AN", 30m, "ml"),
            ("NVL_TUONG_OT", 20m, "ml"));
        Add(rows, "KV_CHIEN_108", ("NVL_CANH_GA", 300m, "g"), ("NVL_NUOC_MAM_PHA", 30m, "ml"),
            ("NVL_TOI", 15m, "g"), ("NVL_DAU_AN", 30m, "ml"));
        Add(rows, "KV_CHIEN_109", ("NVL_TOM_SU", 180m, "g"), ("NVL_BOT_CHIEN_GION", 70m, "g"),
            ("NVL_DAU_AN", 40m, "ml"), ("NVL_TUONG_OT", 20m, "ml"));
        Add(rows, "KV_CHIEN_110", ("NVL_DAU_HU", 250m, "g"), ("NVL_SA", 20m, "g"),
            ("NVL_DAU_AN", 30m, "ml"), ("NVL_NUOC_TUONG", 20m, "ml"));

        Add(rows, "MC_COM_111", ("NVL_GAO_TAM", 150m, "g"), ("NVL_SUON_HEO", 180m, "g"),
            ("NVL_BI_HEO", 50m, "g"), ("NVL_CHA_TRUNG", 80m, "g"), ("NVL_DUA_LEO", 50m, "g"));
        Add(rows, "MC_COM_112", ("NVL_GAO_TAM", 150m, "g"), ("NVL_SUON_HEO", 200m, "g"),
            ("NVL_NUOC_MAM_PHA", 40m, "ml"), ("NVL_DUA_LEO", 50m, "g"));
        Add(rows, "MC_COM_113", ("NVL_GAO_JASMINE", 180m, "g"), ("NVL_TRUNG_GA", 2m, "qua"),
            ("NVL_LAP_XUONG", 50m, "g"), ("NVL_DAU_HA_LAN", 40m, "g"),
            ("NVL_TOM_SU", 40m, "g"), ("NVL_DAU_AN", 20m, "ml"));
        Add(rows, "MC_COM_114", ("NVL_GAO_JASMINE", 180m, "g"), ("NVL_TOM_SU", 70m, "g"),
            ("NVL_MUC_ONG", 70m, "g"), ("NVL_RAU_CU_THAP_CAM", 80m, "g"), ("NVL_DAU_AN", 20m, "ml"));
        Add(rows, "MC_COM_115", ("NVL_GAO_JASMINE", 150m, "g"), ("NVL_THIT_BO_THAN", 150m, "g"),
            ("NVL_OT_CHUONG", 60m, "g"), ("NVL_HANH_TAY", 40m, "g"), ("NVL_NUOC_TUONG", 25m, "ml"));

        Add(rows, "MC_PHO_116", ("NVL_BANH_PHO_TUOI", 200m, "g"), ("NVL_NAM_BO", 120m, "g"),
            ("NVL_NUOC_DUNG_BO", 500m, "ml"), ("NVL_HANH_TAY", 20m, "g"), ("NVL_RAU_THOM", 20m, "g"));
        Add(rows, "MC_PHO_117", ("NVL_BANH_PHO_TUOI", 200m, "g"), ("NVL_THIT_BO_THAN", 60m, "g"),
            ("NVL_NAM_BO", 70m, "g"), ("NVL_NUOC_DUNG_BO", 500m, "ml"),
            ("NVL_HANH_TAY", 20m, "g"), ("NVL_RAU_THOM", 20m, "g"));
        Add(rows, "MC_PHO_118", ("NVL_BUN_TUOI", 220m, "g"), ("NVL_RIEU_CUA", 120m, "g"),
            ("NVL_DAU_HU", 80m, "g"), ("NVL_CA_CHUA", 80m, "g"), ("NVL_NUOC_DUNG_RIEU", 500m, "ml"));
        Add(rows, "MC_PHO_119", ("NVL_BUN_TUOI", 220m, "g"), ("NVL_THIT_VAI_HEO", 180m, "g"),
            ("NVL_NUOC_MAM_PHA", 40m, "ml"), ("NVL_RAU_SONG", 70m, "g"), ("NVL_DAU_PHONG", 15m, "g"));
        Add(rows, "MC_PHO_120", ("NVL_HU_TIEU", 220m, "g"), ("NVL_THIT_VAI_HEO", 80m, "g"),
            ("NVL_TOM_SU", 60m, "g"), ("NVL_THIT_HEO_XAY", 40m, "g"),
            ("NVL_NUOC_DUNG_HEO", 500m, "ml"), ("NVL_RAU_THOM", 20m, "g"));

        Add(rows, "MC_MI_121", ("NVL_MI_TRUNG", 180m, "g"), ("NVL_THIT_BO_THAN", 120m, "g"),
            ("NVL_RAU_CU_THAP_CAM", 100m, "g"), ("NVL_NUOC_TUONG", 25m, "ml"), ("NVL_DAU_AN", 20m, "ml"));
        Add(rows, "MC_MI_122", ("NVL_MI_QUANG", 200m, "g"), ("NVL_THIT_GA", 120m, "g"),
            ("NVL_TOM_SU", 50m, "g"), ("NVL_NUOC_DUNG_GA", 300m, "ml"),
            ("NVL_DAU_PHONG", 15m, "g"), ("NVL_RAU_SONG", 30m, "g"));
        Add(rows, "MC_MI_123", ("NVL_MIEN_DONG", 180m, "g"), ("NVL_THIT_CUA", 80m, "g"),
            ("NVL_RAU_CU_THAP_CAM", 80m, "g"), ("NVL_NUOC_TUONG", 20m, "ml"), ("NVL_DAU_AN", 20m, "ml"));
        Add(rows, "MC_MI_124", ("NVL_MI_TRUNG", 200m, "g"), ("NVL_THIT_VIT", 180m, "g"),
            ("NVL_NUOC_DUNG_VIT", 500m, "ml"), ("NVL_NAM_TUOI", 50m, "g"));
        Add(rows, "MC_MI_125", ("NVL_MI_TRUNG", 180m, "g"), ("NVL_HOANH_THANH", 150m, "g"),
            ("NVL_NUOC_DUNG_HEO", 500m, "ml"), ("NVL_CAI_THIA", 60m, "g"));

        Add(rows, "LN_LAU_126", ("NVL_TOM_SU", 120m, "g"), ("NVL_MUC_ONG", 120m, "g"),
            ("NVL_CA_PHI_LE", 120m, "g"), ("NVL_NAM_TUOI", 100m, "g"),
            ("NVL_NUOC_LAU_TOM_YUM", 1.2m, "l"), ("NVL_RAU_AN_LAU", 300m, "g"));
        Add(rows, "LN_LAU_127", ("NVL_THIT_GA", 400m, "g"), ("NVL_NAM_TUOI", 100m, "g"),
            ("NVL_LA_E", 100m, "g"), ("NVL_NUOC_LAU_GA_LA_E", 1.2m, "l"));
        Add(rows, "LN_LAU_128", ("NVL_THIT_BO_THAN", 350m, "g"), ("NVL_HANH_TAY", 100m, "g"),
            ("NVL_RAU_AN_LAU", 300m, "g"), ("NVL_NUOC_LAU_NHUNG_GIAM", 1.2m, "l"),
            ("NVL_BUN_TUOI", 200m, "g"));
        Add(rows, "LN_LAU_129", ("NVL_NAM_TUOI", 300m, "g"), ("NVL_DAU_HU", 200m, "g"),
            ("NVL_RAU_AN_LAU", 300m, "g"), ("NVL_NUOC_LAU_NAM", 1.2m, "l"));
        Add(rows, "LN_LAU_130", ("NVL_CA_KEO", 400m, "g"), ("NVL_RAU_AN_LAU", 300m, "g"),
            ("NVL_CA_CHUA", 100m, "g"), ("NVL_NUOC_LAU_CA_KEO", 1.2m, "l"), ("NVL_BUN_TUOI", 200m, "g"));

        Add(rows, "TM_TRANGMIENG_136", ("NVL_TRUNG_GA", 2m, "qua"), ("NVL_SUA_TUOI", 150m, "ml"),
            ("NVL_SUA_DAC", 50m, "ml"), ("NVL_DUONG", 30m, "g"));
        Add(rows, "TM_TRANGMIENG_137", ("NVL_BOT_RAU_CAU", 10m, "g"),
            ("NVL_NUOC_COT_DUA", 150m, "ml"), ("NVL_DUONG", 50m, "g"));
        Add(rows, "TM_TRANGMIENG_138", ("NVL_KEM_SUA", 120m, "ml"), ("NVL_SUA_TUOI", 80m, "ml"),
            ("NVL_CHANH_DAY", 50m, "g"), ("NVL_GELATIN", 5m, "g"), ("NVL_DUONG", 25m, "g"));
        Add(rows, "TM_TRANGMIENG_139", ("NVL_SUA_TUOI", 100m, "ml"), ("NVL_KEM_SUA", 100m, "ml"),
            ("NVL_GELATIN", 8m, "g"), ("NVL_HANH_NHAN", 10m, "g"), ("NVL_TRAI_VAI", 50m, "g"));
        Add(rows, "TM_TRANGMIENG_140", ("NVL_SUA_CHUA", 150m, "g"), ("NVL_NEP_CAM", 80m, "g"),
            ("NVL_NUOC_COT_DUA", 30m, "ml"), ("NVL_DUONG", 20m, "g"));

        return rows;
    }

    private static void Add(
        ICollection<BomSpec> rows,
        string sellableItemCode,
        params (string MaterialCode, decimal Quantity, string UomCode)[] ingredients)
    {
        foreach ((string materialCode, decimal quantity, string uomCode) in ingredients)
        {
            rows.Add(new BomSpec(sellableItemCode, materialCode, quantity, uomCode));
        }
    }
}
