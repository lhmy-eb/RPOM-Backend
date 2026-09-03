using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class BillingDocumentErrors
{
    public static readonly Error DataIntegrity = Error.Conflict(
        "BillingDocument.DataIntegrity",
        "Dữ liệu tiền, thuế hoặc phí phục vụ không cân bằng; không thể tạo chứng từ.");
}
