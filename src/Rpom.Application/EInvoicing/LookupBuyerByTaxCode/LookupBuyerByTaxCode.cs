using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.EInvoicing.LookupBuyerByTaxCode;

public static class LookupBuyerByTaxCode
{
    public sealed record Query(string TaxCode) : IQuery<Response>;

    public sealed record Response(string TaxCode, string CompanyName, string Address);

    internal sealed class Handler(ITaxCodeLookup lookup) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Result<TaxpayerInfo> r = await lookup.LookupAsync(request.TaxCode.Trim(), ct);
            if (r.IsFailure) return Result.Failure<Response>(r.Error);

            TaxpayerInfo info = r.Value;
            return Result.Success(new Response(info.TaxCode, info.CompanyName, info.Address));
        }
    }
}
