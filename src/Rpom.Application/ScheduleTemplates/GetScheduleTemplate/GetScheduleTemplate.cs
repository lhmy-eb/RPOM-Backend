using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.ScheduleTemplates.GetScheduleTemplate;

public static class GetScheduleTemplate
{
    public sealed record Query(int Id) : IQuery<Response>;

    public sealed record Response(
        int Id, string Name, string? Description, bool IsActive,
        IReadOnlyList<LineResponse> Lines, DateTime CreatedAt, DateTime UpdatedAt);

    public sealed record LineResponse(int Id, byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            ScheduleTemplate? e = await dbContext.ScheduleTemplates
                .Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (e is null)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.NotFound);
            }

            return Result.Success(new Response(
                e.Id, e.Name, e.Description, e.IsActive,
                e.Lines.Select(l => new LineResponse(l.Id, l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount)).ToList(),
                e.CreatedAt, e.UpdatedAt));
        }
    }
}
