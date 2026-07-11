using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Kitchen.GetKitchenNotifications;
public static class GetKitchenNotifications
{
    public sealed record Query(long? SinceId, int Limit = 50) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Notification> Notifications, long? LatestId);

    public sealed record Notification(
        long Id,
        string Type,
        string Title,
        string Body,
        int? RefItemId,
        int? CreatedByKitchenStationId,
        string? CreatedByKitchenStationName,
        DateTime CreatedAt);

    internal sealed class Validator : AbstractValidator<Query>
    {
        public Validator() => RuleFor(x => x.Limit).InclusiveBetween(1, 200);
    }

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            IQueryable<Domain.Operations.KitchenNotification> q = db.KitchenNotifications;

            if (request.SinceId is { } since)
                q = q.Where(n => n.Id > since);

            var rows = await q
                .OrderByDescending(n => n.Id)
                .Take(request.Limit)
                .Select(n => new Notification(
                    n.Id, n.Type, n.Title, n.Body, n.RefItemId,
                    n.CreatedByKitchenStationId,
                    n.CreatedByKitchenStationId == null
                        ? null
                        : db.KitchenStations
                            .Where(s => s.Id == n.CreatedByKitchenStationId)
                            .Select(s => s.Name).FirstOrDefault(),
                    n.CreatedAt))
                .ToListAsync(ct);

            long? latestId = rows.Count > 0 ? rows[0].Id : request.SinceId;
            return Result.Success(new Response(rows, latestId));
        }
    }
}
