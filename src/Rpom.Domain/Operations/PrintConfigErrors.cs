using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintConfigErrors
{
    public static readonly Error PrinterNotRegistered = Error.Conflict(
        "PrintConfig.PrinterNotRegistered",
        "May in chua duoc Print Service dang ky cho quay/bep nay.");

    public static readonly Error InvalidScope = Error.Failure(
        "PrintConfig.InvalidScope",
        "Phai chi dinh dung mot trong hai: quay (CounterId) hoac bep (KitchenStationId).");
}
