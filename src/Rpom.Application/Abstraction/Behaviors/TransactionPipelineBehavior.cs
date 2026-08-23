using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.Behaviors;

/// <summary>
///     Wraps every <see cref="IBaseCommand" /> in a single database transaction so that
///     handlers with multiple <c>SaveChangesAsync</c> calls remain atomic — all-or-nothing.
///     Uses <c>CreateExecutionStrategy</c> so it is compatible with Npgsql's retry-on-failure
///     policy. Runs innermost (closest to the handler), after validation.
/// </summary>
internal sealed class TransactionPipelineBehavior<TRequest, TResponse>(
    IDbContext dbContext)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IBaseCommand
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // A handler may dispatch another command (ApproveLockSuggestion sends LockItemArea per
        // approved dish). That inner command reaches this behavior too, and opening a second
        // transaction on the same connection throws "The connection is already in a transaction".
        // The outer command owns the unit of work: join it, and let the outer commit or roll back
        // decide for both — the same ownership rule the SQL side expresses with @@TRANCOUNT.
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await next();
        }

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction tx =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                TResponse response = await next();
                if (response is Result { IsFailure: true })
                {
                    await tx.RollbackAsync(cancellationToken);
                    return response;
                }
                await tx.CommitAsync(cancellationToken);
                return response;
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }
}
