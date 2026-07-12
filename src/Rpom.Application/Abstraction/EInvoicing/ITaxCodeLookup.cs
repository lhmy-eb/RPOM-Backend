using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoicing;

/// <summary>Looks up a company by tax code. Routed through QuickMasterAPI (whitelisted IP).</summary>
public interface ITaxCodeLookup
{
    Task<Result<TaxpayerInfo>> LookupAsync(string taxCode, CancellationToken ct);
}

public sealed record TaxpayerInfo(string TaxCode, string CompanyName, string Address);
