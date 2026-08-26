using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Quartz;
using Rpom.Application;
using Rpom.Application.Abstraction.Authentication;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Authorization;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Abstraction.Export;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Kitchen;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Scheduling.EventHandlers;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Authentication;
using Rpom.Infrastructure.Authorization;
using Rpom.Infrastructure.Clock;
using Rpom.Infrastructure.Configuration;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Database.Seeding;
using Rpom.Infrastructure.Database.Seeding.Demo;
using Rpom.Infrastructure.Database.Seeding.Essential;
using Rpom.Infrastructure.Database.Seeding.Presentation;
using Rpom.Infrastructure.Export;
using Rpom.Infrastructure.Inventory;
using Rpom.Infrastructure.Kitchen;
using Rpom.Infrastructure.Outbox;
using Rpom.Infrastructure.Pricing;
using Rpom.Infrastructure.Scheduling;
using Rpom.Infrastructure.Tables;
using Rpom.Infrastructure.Versioning;
using CurrentStaffImpl = Rpom.Infrastructure.User.CurrentStaff;

namespace Rpom.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        return services
            .AddDomainEventHandlers()
            .AddDatabase(configuration)
            .AddHealthChecks(configuration)
            .AddAuthenticationInternal(configuration)
            .AddAuthorizationInternal()
            .AddPayments(configuration)
            .AddEInvoicing()
            .AddSeeding(configuration)
            .AddCloudinary(configuration);
    }

    private static IServiceCollection AddCloudinary(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Upload.CloudinarySettings>(
            configuration.GetSection(Upload.CloudinarySettings.SectionName));
        services.AddScoped<
            Application.Abstraction.Upload.IMediaUploader,
            Upload.CloudinaryMediaUploader>();
        return services;
    }

    private static IServiceCollection AddPayments(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Payments.SePayOptions>(
            configuration.GetSection(Payments.SePayOptions.SectionName));
        services.AddScoped<
            Application.Abstraction.Payments.IQrPaymentGateway,
            Payments.SePayQrPaymentGateway>();
        return services;
    }

    private static IServiceCollection AddEInvoicing(this IServiceCollection services)
    {
        services.AddScoped<EInvoicing.IEInvoiceConfig, EInvoicing.EInvoiceConfig>();
        services.AddHttpClient<
            Application.Abstraction.EInvoicing.IEInvoiceGateway,
            EInvoicing.MInvoiceGateway>();
        services.AddHttpClient<
            Application.Abstraction.EInvoicing.ITaxCodeLookup,
            EInvoicing.QuickMasterTaxCodeLookup>();
        services.AddScoped<
            Application.Abstraction.EInvoicing.IEInvoicePublishService,
            Application.EInvoicing.PublishEInvoice.EInvoicePublishService>();
        return services;
    }

    private static IServiceCollection AddSeeding(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BootstrapOptions>(configuration.GetSection(BootstrapOptions.SectionName));
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));

        // Essential — always seeded
        services.AddSingleton<AccessSeeder>();
        services.AddSingleton<BootstrapStaffSeeder>();
        services.AddSingleton<PrintServiceAccountSeeder>();
        services.AddSingleton<SystemLookupSeeder>();
        services.AddSingleton<ConfigValueSeeder>();
        services.AddSingleton<RoundingConfigSeeder>();

        // Demo — only when Seed:Demo=true
        services.AddSingleton<DemoRestaurantSeeder>();
        services.AddSingleton<DemoMenuSeeder>();
        services.AddSingleton<DemoPricingSeeder>();
        services.AddSingleton<DemoStaffSeeder>();
        services.AddSingleton<DemoOperationsSeeder>();
        services.AddSingleton<DemoInventorySeeder>();
        services.AddSingleton<DemoDataSeeder>();

        // Production presentation baseline — create once when Seed:PresentationBaseline=true.
        // These share one scoped DbContext so the orchestrator can keep all stages atomic.
        services.AddScoped<PresentationValidationSeeder>();
        services.AddScoped<PresentationRestaurantSeeder>();
        services.AddScoped<PresentationMenuSeeder>();
        services.AddScoped<PresentationPricingSeeder>();
        services.AddScoped<PresentationInventorySeeder>();
        services.AddScoped<PresentationBaselineSeeder>();
        services.AddScoped<PresentationReportHistorySeeder>();

        return services;
    }

    private static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<InsertOutboxMessagesInterceptor>();
        services.TryAddSingleton<ConcurrencyVersionInterceptor>();

        services.AddDbContext<IDbContext, ApplicationDbContext>((sp, options) =>
            options
                .UseNpgsql(
                    configuration.GetConnectionString("Database"),
                    npgsqlOptions => npgsqlOptions
                        .EnableRetryOnFailure()
                        .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                        .UseVector())
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(
                    sp.GetRequiredService<InsertOutboxMessagesInterceptor>(),
                    sp.GetRequiredService<ConcurrencyVersionInterceptor>()));

        services.Configure<OutboxOptions>(configuration.GetSection("Rpom:Outbox"));
        services.ConfigureOptions<ConfigureProcessOutboxJob>();
        services.ConfigureOptions<ConfigureMarkLateOrderItemsJob>();
        // NullLockSuggestionAdvisor stays in the codebase as the documented "LLM unavailable"
        // fallback contract, but LockSuggestionAdvisor (real Azure OpenAI advisor) is what's wired
        // up — it already returns null itself when azure_openai.* config is missing/empty.
        services.AddHttpClient<Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline.ILockSuggestionAdvisor,
            Ai.LockSuggestionAdvisor>();
        services.AddScoped<Rpom.Application.Abstraction.Ai.ILockSuggestionTools, Ai.LockSuggestionTools>();
        services.AddHttpClient<Ai.Chat.AzureChatCompletionClient>();
        services.AddHttpClient<Rpom.Application.Abstraction.Ai.IEmbeddingService, Ai.Chat.AzureEmbeddingClient>();
        services.AddScoped<Ai.Chat.AssistantToolDispatcher>();
        services.AddScoped<IAiAnalysisPromptStore, Ai.Chat.AiAnalysisPromptStore>();
        services.AddScoped<Rpom.Application.Abstraction.Ai.IAgentService, Ai.Chat.AgentService>();
        services.AddScoped<Rpom.Application.Abstraction.Ai.IRestaurantKnowledgeIndexer, Ai.Chat.RestaurantKnowledgeIndexer>();
        services.ConfigureOptions<Ai.ConfigureLockSuggestionJob>();
        services.ConfigureOptions<ConfigureAutoUnlockAllItemsJob>();
        services.ConfigureOptions<ConfigureAutoGenerateScheduleJob>();
        services.ConfigureOptions<ConfigureAutoPublishScheduleJob>();
        services.ConfigureOptions<ConfigureSwapMaintenanceJob>();
        services.ConfigureOptions<ConfigureExpireSwapsOnWorkDateJob>();
        services.ConfigureOptions<EInvoicing.ConfigureEInvoicePublishJob>();

        services.TryAddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddScoped<ICurrentStaff, CurrentStaffImpl>();
        services.AddScoped<ICurrentTerminal, User.CurrentTerminal>();
        services.AddScoped<IConfigValueService, ConfigValueService>();
        services.AddScoped<IVersionService, VersionService>();
        services.AddMemoryCache();
        services.AddScoped<IRoundingConfig, RoundingConfigService>();
        services.AddScoped<IRoundingCacheInvalidator>(sp =>
            (RoundingConfigService)sp.GetRequiredService<IRoundingConfig>());
        services.AddScoped<IMenuPriceResolver, MenuPriceResolver>();
        services.AddScoped<ICartRecomputeService, CartRecomputeService>();
        services.AddScoped<ITicketRecomputeService, TicketRecomputeService>();
        services.AddScoped<IRefreshPaymentTotalsService, RefreshPaymentTotalsService>();
        services.AddScoped<ITableOperationGuard, TableOperationGuard>();
        services.AddScoped<ITicketTableModeService, TicketTableModeService>();
        services.AddScoped<ITableRowLockService, PostgresTableRowLockService>();
        services.AddScoped<IReservationHoldGuard, ReservationHoldGuard>();
        services.AddScoped<Rpom.Application.Configuration.TicketTableModeTransitionGuard>();
        services.AddScoped<IStockMovementService, StockMovementService>();
        services.AddScoped<IStockAvailabilityService, StockAvailabilityService>();
        services.AddScoped<ICookTimeEstimator, CookTimeEstimator>();
        services.AddScoped<IUomConverter, UomConverter>();
        services.AddScoped<IReportExportService, SyncfusionReportExportService>();
        services.AddScoped<IEmailSender, Email.SmtpEmailSender>();
        services.AddScoped<SchedulePublishedEmailHandler>();
        services.AddScoped<ScheduleAssignmentReassignedEmailHandler>();
        services.AddScoped<SwapRequestCreatedEmailHandler>();
        services.AddScoped<SwapReviewedEmailHandler>();

        services.AddQuartz(configurator =>
        {
            var scheduler = Guid.NewGuid();
            configurator.SchedulerId = $"default-id-{scheduler}";
            configurator.SchedulerName = $"default-name-{scheduler}";

            // In-memory job store (default). Jobs not persisted across restarts.
            // TODO: switch to UsePersistentStore (Postgres) once migrations create
            // the qrtz_* tables — then jobs survive restart + support clustering.
            //
            // configurator.UsePersistentStore(persistenceOptions =>
            // {
            //     persistenceOptions.UsePostgres(cfg =>
            //         {
            //             cfg.ConnectionString = configuration.GetConnectionString("Database")!;
            //             cfg.TablePrefix = "public.qrtz_";
            //         },
            //         "rpom");
            //     persistenceOptions.UseSystemTextJsonSerializer();
            //     persistenceOptions.UseProperties = true;
            // });
        });

        services.AddQuartzHostedService(options => { options.WaitForJobsToComplete = true; });

        return services;
    }

    private static IServiceCollection AddHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddHealthChecks()
            .AddNpgSql(configuration.GetConnectionString("Database")!);
        return services;
    }

    private static IServiceCollection AddDomainEventHandlers(this IServiceCollection services)
    {
        Type[] domainEventHandlers = AssemblyReference.Assembly
            .GetTypes()
            .Where(t => t.IsAssignableTo(typeof(IDomainEventHandler)))
            .ToArray();

        foreach (Type domainEventHandler in domainEventHandlers)
        {
            services.TryAddScoped(domainEventHandler);

            Type domainEvent = domainEventHandler
                .GetInterfaces()
                .Single(i => i.IsGenericType)
                .GetGenericArguments()
                .Single();

            Type closedIdempotentHandler = typeof(IdempotentDomainEventHandler<>).MakeGenericType(domainEvent);

            services.Decorate(domainEventHandler, closedIdempotentHandler);
        }

        return services;
    }

    private static IServiceCollection AddAuthenticationInternal(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations();

        JwtOptions jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // Disable inbound claim mapping: keep raw JWT claim names (e.g. "sub")
                // instead of the legacy mapping to ClaimTypes.NameIdentifier.
                options.MapInboundClaims = false;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidAudience = jwtOptions.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Secret)),
                    ClockSkew = TimeSpan.Zero,
                    NameClaimType = CustomClaims.Username
                };
            });

        services.AddHttpContextAccessor();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        return services;
    }

    private static IServiceCollection AddAuthorizationInternal(this IServiceCollection services)
    {
        services.AddTransient<IClaimsTransformation, CustomClaimsTransformation>();
        services.AddTransient<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddTransient<IAuthorizationPolicyProvider, PermissionAuthorizationPolicyProvider>();
        services.AddScoped<IPermissionService, PermissionService>();
        return services;
    }
}
