using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rpom.Application.Abstraction.Behaviors;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Printing;
using Rpom.Application.Scheduling;

namespace Rpom.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddMediatR(config =>
        {
            config.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);

            config.AddOpenBehavior(typeof(ExceptionHandlingPipelineBehavior<,>));
            config.AddOpenBehavior(typeof(LoggingPipelineBehavior<,>));
            config.AddOpenBehavior(typeof(ValidationPipelineBehavior<,>));
            config.AddOpenBehavior(typeof(TransactionPipelineBehavior<,>));
        });

        services.AddValidatorsFromAssembly(
            typeof(DependencyInjection).Assembly,
            includeInternalTypes: true);

        services.AddScoped<IPrintJobEnqueuer, PrintJobEnqueuer>();
        services.AddScoped<IScheduleDraftService, ScheduleDraftService>();

        return services;
    }
}
