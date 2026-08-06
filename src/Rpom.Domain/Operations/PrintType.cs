namespace Rpom.Domain.Operations;

/// <summary>PrintJob.PrintType / PrintConfig.PrintType / PrintTemplate.PrintType.</summary>
public static class PrintType
{
    /// <summary>Provisional bill (tạm tính) — cashier-triggered.</summary>
    public const string TamTinh = "TAM_TINH";

    /// <summary>Final paid bill (kết thúc) — auto on full payment or cashier-triggered.</summary>
    public const string KetThuc = "KET_THUC";

    /// <summary>Kitchen order slip (in bếp) — auto on SendOrder.</summary>
    public const string Bep = "BEP";

    /// <summary>Item-check slip (phiếu kiểm món) — cashier-triggered, no money on it.</summary>
    public const string KiemMon = "KIEM_MON";
}
