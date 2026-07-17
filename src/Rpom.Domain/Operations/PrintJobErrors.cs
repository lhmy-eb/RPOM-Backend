using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintJobErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "PrintJob.NotFound", "Lenh in khong ton tai.");

    public static readonly Error ConfigMissing = Error.Conflict(
        "PrintJob.ConfigMissing", "Chua cau hinh may in cho loai in nay.");

    public static readonly Error InvalidPrintType = Error.Failure(
        "PrintJob.InvalidPrintType", "Loai in khong hop le.");

    public static readonly Error InvalidStatus = Error.Failure(
        "PrintJob.InvalidStatus", "Trang thai lenh in khong hop le.");

    public static readonly Error EntityNotFound = Error.NotFound(
        "PrintJob.EntityNotFound", "Du lieu nguon cua lenh in khong ton tai.");
}
