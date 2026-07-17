using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintTemplateErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "PrintTemplate.NotFound", "Mau in khong ton tai.");

    public static readonly Error EmptyFile = Error.Failure(
        "PrintTemplate.EmptyFile", "File mau in rong.");
}
