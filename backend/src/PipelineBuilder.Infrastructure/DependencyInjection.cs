using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Net.Sockets;
using TickerQ.Dashboard.DependencyInjection;
using Npgsql;
using Polly;
using Polly.Registry;
using Polly.Retry;
using PipelineBuilder.Infrastructure.Dashboard;
using PipelineBuilder.Infrastructure.Email;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.PluginSdk;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Health;
using PipelineBuilder.Infrastructure.JobHandlers;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.Scheduling;
using PipelineBuilder.Infrastructure.Settings;
using PipelineBuilder.Infrastructure.Providers;
using TickerQ.DependencyInjection;

namespace PipelineBuilder.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // TickerQ 2.x's generated module initializers overwrite registrations from other assemblies.
        TickerQInstanceFactory.Initialize();
        services.AddDataProtection();
        services.AddResiliencePipeline("postgres-input", builder => builder.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(250),
            MaxDelay = TimeSpan.FromSeconds(2),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            ShouldHandle = new PredicateBuilder()
                .Handle<NpgsqlException>(exception => exception.IsTransient)
                .Handle<SocketException>()
                .Handle<TimeoutException>()
        }));
        services.AddOptions<PipelineFileOptions>().Bind(configuration.GetSection(PipelineFileOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<PipelineAlertOptions>().Bind(configuration.GetSection(PipelineAlertOptions.SectionName))
            .Validate(options => string.IsNullOrWhiteSpace(options.Recipients) ||
                options.Recipients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(recipient => new EmailAddressAttribute().IsValid(recipient)),
                "PipelineAlerts:Recipients must contain comma-separated email addresses.")
            .ValidateOnStart();
        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName))
            .Validate(options => options.SmtpPort is > 0 and <= 65535, "Email:SmtpPort must be between 1 and 65535.")
            .ValidateOnStart();
        services.AddPipelineApiClient();
        services.AddSingleton(ProviderPluginRegistry.Load(Path.GetFullPath(configuration["Plugins:Directory"] ??
            Path.Combine(AppContext.BaseDirectory, "plugins"))));
        services.AddSingleton<IProviderPluginFrontendCatalog, ProviderPluginFrontendCatalog>();
        services.AddProviderPluginHttpClient();
        services.AddSingleton<ServerPaths>();
        services.AddScoped<IPipelineFiles>(provider => new PipelineFiles(provider.GetRequiredService<ServerPaths>(),
            provider.GetRequiredService<ResiliencePipelineProvider<string>>().GetPipeline("postgres-input"),
            provider.GetRequiredService<PipelineApiClient>(), provider.GetRequiredService<IManagedFileCatalog>(),
            provider.GetRequiredService<ILogger<PipelineFiles>>(), provider.GetRequiredService<ProviderPluginRegistry>(),
            provider.GetRequiredService<IProviderPluginHttpClientFactory>(), provider.GetRequiredService<IProviderPluginEndpointPolicy>()));
        services.AddScoped<IManagedFileCatalog, ManagedFileCatalog>();
        services.AddDbContext<PipelineDbContext>(options => options.UseNpgsql(configuration.GetConnectionString(PipelineDbContext.ConnectionStringName)
            ?? throw new InvalidOperationException("Configure ConnectionStrings:Pipelines using user-secrets or environment variables.")));
        services.AddOptions<PipelineSecretsOptions>().BindConfiguration(PipelineSecretsOptions.SectionName)
            .Validate(options => IsValidEncryptionKey(options.EncryptionKey), "PipelineSecrets:EncryptionKey must be Base64 for exactly 32 random bytes.")
            .ValidateOnStart();
        services.AddSingleton<PipelineSecretProtector>();
        services.AddSingleton<PipelineWorkerSettings>();
        services.AddSingleton<IPipelineWorkerSettings>(provider => provider.GetRequiredService<PipelineWorkerSettings>());
        services.AddIdentityCore<PipelineUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.SignIn.RequireConfirmedEmail = true;
            options.Password.RequiredLength = 12;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireNonAlphanumeric = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<PipelineDbContext>().AddSignInManager().AddDefaultTokenProviders();
        services.AddScoped<IAccountGateway, AccountGateway>();
        services.AddSingleton<IEmailRenderer, FluidEmailRenderer>();
        services.AddScoped<IRunFailureAlerts, RunFailureAlertPublisher>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IPipelineRepository, PipelineRepository>();
        services.AddScoped<IPipelineSecretRepository, PipelineSecretRepository>();
        services.AddScoped<IWorkerSettingsPersistence, WorkerSettingsPersistence>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IDesignerQueries, DesignerQueries>();
        services.AddScoped<IScheduleRepository, ScheduleRepository>();
        services.AddScoped<IScheduleQueries, ScheduleQueries>();
        services.AddSingleton<ICronExpressions, NCrontabCronExpressions>();
        services.AddSingleton<IScheduleTriggers, TickerScheduleTriggers>();
        services.AddSingleton<PipelineWorkerState>();
        services.AddHostedService<JobInitializer>();
        services.AddHostedService<EmailOutboxWorker>();
        services.AddHostedService<FileTriggerWorker>();
        services.AddHostedService<RabbitMqTriggerWorker>();
        services.AddHostedService<KafkaTriggerWorker>();
        services.AddHostedService<ProviderPluginTriggerWorker>();
        services.AddSingleton<ProviderPluginStopSubscriptions>();
        services.AddSingleton<RabbitMqStopSubscriptions>();
        services.AddSingleton<KafkaStopSubscriptions>();
        services.AddSingleton<IRunStopSubscriptions, ReactiveStopSubscriptions>();
        services.AddTickerQ(options =>
        {
            options.SetMaxConcurrency(1);
            if (environment.IsDevelopment()) options.AddDashboard(dashboard =>
            {
                dashboard.BasePath = "/tickerq-dashboard";
                dashboard.CorsOrigins = ["http://localhost:5050"];
                dashboard.EnableBuiltInAuth = false;
            });
        });
        if (environment.IsDevelopment())
        {
            services.AddOptions<MvcOptions>().Configure<ILoggerFactory>((options, loggerFactory) =>
            {
                options.InputFormatters.Insert(0, new DashboardJsonInputFormatter(loggerFactory));
                options.OutputFormatters.Insert(0, new DashboardJsonOutputFormatter());
            });
        }
        else
        {
            services.AddControllers().ConfigureApplicationPartManager(manager =>
            {
                foreach (var part in manager.ApplicationParts.Where(part => part.Name == "TickerQ.Dashboard").ToArray())
                    manager.ApplicationParts.Remove(part);
            });
        }
        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ??
            (environment.IsDevelopment() ? new[] { "http://localhost:5173" } : Array.Empty<string>());
        if (origins.Length == 0)
            throw new InvalidOperationException("Configure Cors:AllowedOrigins with the trusted frontend origins before starting outside Development.");
        services.AddCors(options => options.AddPolicy(CorsPolicyNames.Designer, policy => policy.WithOrigins(origins)
            .WithMethods("GET", "POST", "PUT", "DELETE").WithHeaders("Authorization", "Content-Type", "X-CSRF-TOKEN")));
        services.AddHealthChecks().AddCheck<WorkerHealthCheck>("worker", tags: ["ready"]).AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);
        return services;
    }

    private static bool IsValidEncryptionKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        try { return Convert.FromBase64String(value).Length == 32; }
        catch (FormatException) { return false; }
    }
}
