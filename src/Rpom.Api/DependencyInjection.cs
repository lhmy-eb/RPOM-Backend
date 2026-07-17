using Rpom.Api.Endpoints;
using Rpom.Api.Middleware;

namespace Rpom.Api;

public static class DependencyInjection
{
    public static IServiceCollection AddPresentation(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddEndpointsApiExplorer();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddProblemDetails();

        // Origins come from Cors:AllowedOrigins so a deployed frontend can be allowed
        // via Cors__AllowedOrigins__0 in the server env, with no rebuild.
        string[] allowedOrigins = configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? [];

        services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
                policy
                    .WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials());
        });

        services.AddEndpoints(typeof(DependencyInjection).Assembly);
        return services;
    }
}
