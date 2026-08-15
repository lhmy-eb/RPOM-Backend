using Microsoft.Extensions.Options;
using Rpom.Api;
using Rpom.Api.Endpoints;
using Rpom.Api.Extensions;
using Rpom.Api.Middleware;
using Rpom.Application;
using Rpom.Infrastructure;
using Rpom.Infrastructure.Database.Seeding;
using Rpom.Infrastructure.Database.Seeding.Demo;
using Rpom.Infrastructure.Database.Seeding.Essential;
using Rpom.Infrastructure.Database.Seeding.Presentation;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Production must never sign tokens with the placeholder key committed to the repo:
// anyone who can read appsettings.json could otherwise mint a valid token for any account.
if (builder.Environment.IsProduction())
{
    const string placeholderSecret =
        "REPLACE_ME_WITH_A_LONG_RANDOM_SECRET_AT_LEAST_32_CHARS_LONG";
    string? jwtSecret = builder.Configuration["Jwt:Secret"];

    if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret == placeholderSecret)
    {
        throw new InvalidOperationException(
            "Jwt:Secret is unset or still the placeholder. Set Jwt__Secret in /etc/rpom/prod.env "
            + "before starting the API in Production.");
    }
}

builder.Host.UseSerilog((context, loggerConfig) =>
    loggerConfig.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSwaggerGenWithAuth();

builder.Services
    .AddApplication(builder.Configuration)
    .AddPresentation(builder.Configuration)
    .AddInfrastructure(builder.Configuration);

builder.Services.AddAuthorization();

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwaggerWithUi();
}

app.ApplyMigrations();

// Seed essential data — always runs (access catalog, system lookups, config, rounding).
await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
{
    AccessSeeder accessSeeder = scope.ServiceProvider.GetRequiredService<AccessSeeder>();
    await accessSeeder.SeedAsync();

    BootstrapStaffSeeder bootstrapStaffSeeder =
        scope.ServiceProvider.GetRequiredService<BootstrapStaffSeeder>();
    await bootstrapStaffSeeder.SeedAsync();

    PrintServiceAccountSeeder printServiceAccountSeeder =
        scope.ServiceProvider.GetRequiredService<PrintServiceAccountSeeder>();
    await printServiceAccountSeeder.SeedAsync();

    SystemLookupSeeder systemLookupSeeder = scope.ServiceProvider.GetRequiredService<SystemLookupSeeder>();
    await systemLookupSeeder.SeedAsync();

    ConfigValueSeeder configSeeder = scope.ServiceProvider.GetRequiredService<ConfigValueSeeder>();
    await configSeeder.SeedAsync();

    RoundingConfigSeeder roundingConfigSeeder = scope.ServiceProvider.GetRequiredService<RoundingConfigSeeder>();
    await roundingConfigSeeder.SeedAsync();
}

// Optional presentation data runs only under its explicit flags; demo data only when Seed:Demo=true.
// Every decision resolves first so a forbidden Production demo flag aborts startup before any
// presentation write occurs.
SeedOptions seedOptions = app.Services.GetRequiredService<IOptions<SeedOptions>>().Value;
(bool runPresentation, bool runPresentationReportHistory, bool runDemo) = SeedExecutionPolicy.Resolve(
    app.Environment.EnvironmentName,
    seedOptions.Demo,
    seedOptions.PresentationBaseline,
    seedOptions.PresentationReportHistory);

if (runPresentation)
{
    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
    PresentationBaselineSeeder presentationSeeder =
        scope.ServiceProvider.GetRequiredService<PresentationBaselineSeeder>();
    await presentationSeeder.SeedAsync();
}

if (runPresentationReportHistory)
{
    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
    PresentationReportHistorySeeder reportHistorySeeder =
        scope.ServiceProvider.GetRequiredService<PresentationReportHistorySeeder>();
    await reportHistorySeeder.SeedAsync();
}

if (runDemo)
{
    DemoDataSeeder demoDataSeeder = app.Services.GetRequiredService<DemoDataSeeder>();
    await demoDataSeeder.SeedAsync();
}

app.UseCors();
app.UseLogContext();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapEndpoints();

app.Run();
