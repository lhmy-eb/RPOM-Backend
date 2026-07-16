using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDocuments;

/// <summary>
///     Shared logic for creating a cash voucher: resolve the OPEN drawer at a counter,
///     validate the DocumentType matches the intended direction, and generate the next code.
/// </summary>
internal static class CashDocumentFactory
{
    public sealed record Context(long CashDrawerSessionId, DocumentType Type);

    public static async Task<Result<Context>> ResolveAsync(
        IDbContext db, int counterId, int documentTypeId, string expectedDirection, CancellationToken ct)
    {
        long? sessionId = await db.CashDrawerSessions
            .Where(d => d.CounterId == counterId && d.Status == CashDrawerStatus.Open)
            .Select(d => (long?)d.Id)
            .FirstOrDefaultAsync(ct);
        if (sessionId is null)
        {
            return Result.Failure<Context>(CashDocumentErrors.CashDrawerNotOpen);
        }

        DocumentType? type = await db.DocumentTypes
            .FirstOrDefaultAsync(t => t.Id == documentTypeId && t.IsActive, ct);
        if (type is null || type.Direction != expectedDirection)
        {
            return Result.Failure<Context>(CashDocumentErrors.DocumentTypeInvalid);
        }

        return Result.Success(new Context(sessionId.Value, type));
    }

    public static async Task<string> NextCodeAsync(
        IDbContext db, string direction, DateOnly date, CancellationToken ct)
    {
        int count = await db.Documents
            .CountAsync(d => d.Direction == direction && d.DocumentDate == date, ct);
        string prefix = direction == DocumentDirection.Receive ? "PT" : "PC";
        return $"{prefix}-{date:yyyyMMdd}-{count + 1:D3}";
    }
}
