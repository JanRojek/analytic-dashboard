using System.ComponentModel.DataAnnotations;

using AnalyticDashboard.Application.Analytics.QueryDataset;
using AnalyticDashboard.Application.Auth.Accounts;
using AnalyticDashboard.Application.Auth.Email;
using AnalyticDashboard.Application.Common.Persistence;
using AnalyticDashboard.Application.Dashboards.Persistence;
using AnalyticDashboard.Application.Datasets.GetDatasetRows;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Datasets.Persistence;
using AnalyticDashboard.Application.Profiling;
using AnalyticDashboard.Application.Storage;
using AnalyticDashboard.Application.Widgets.Persistence;
using AnalyticDashboard.Infrastructure.Auth.Email;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Identity;
using AnalyticDashboard.Infrastructure.Repositories;
using AnalyticDashboard.Infrastructure.Services.Analytics;
using AnalyticDashboard.Infrastructure.Services.Datasets;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Services.Profiling;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MimeKit;

namespace AnalyticDashboard.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Missing connection string 'Default'.");

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.AddScoped<IUnitOfWork>(
            serviceProvider =>
                serviceProvider.GetRequiredService<AppDbContext>()
        );

        services.AddScoped<IDatasetRepository, DatasetRepository>();

        services.AddScoped<IDatasetVersionRepository, DatasetVersionRepository>();

        services.AddScoped<IImportJobRepository, ImportJobRepository>();


        services.AddScoped<IImportSessionRepository, ImportSessionRepository>();
        services.AddScoped<IValidatedImportArtifactStore, ValidatedImportArtifactStore>();

        services.AddOptions<ImportArtifactRetentionOptions>()
            .Bind(configuration.GetSection("ImportArtifactRetention"))
            .Validate(options => options.OwnerBudgetBytes >= 0 && options.HostBudgetBytes >= 0,
                "Import artifact retention budgets must be non-negative.")
            .ValidateOnStart();

        services.AddScoped<IImportSessionLifecycleStore, ImportSessionLifecycleStore>();

        services.AddOptions<ImportSessionOptions>()
            .Bind(configuration.GetSection("ImportSessions"))
            .Validate(
                options => options.Lifetime >= TimeSpan.FromMinutes(1)
                    && options.Lifetime <= TimeSpan.FromDays(7),
                "ImportSessions:Lifetime must be between 1 minute and 7 days."
            )
            .Validate(
                options => options.MaxActiveSessionsPerOwner is >= 1 and <= 100,
                "ImportSessions:MaxActiveSessionsPerOwner must be between 1 and 100."
            )
            .ValidateOnStart();

        services.AddScoped<LocalFileStorage>();
        services.AddScoped<DashboardThumbnailStore>();

        services.AddScoped<IFileStorage>(
            serviceProvider => serviceProvider.GetRequiredService<LocalFileStorage>()
        );

        services.AddScoped<IStorageNamespaceCloser>(
            serviceProvider => serviceProvider.GetRequiredService<LocalFileStorage>()
        );

        services.AddScoped<IDatasetProfileReader, DuckDbDatasetProfileReader>();

        services.AddScoped<DuckDbParquetExecutor>();

        services.AddScoped<IDatasetRowsReader, DuckDbDatasetRowsReader>();

        services.AddScoped<IDashboardRepository, DashboardRepository>();

        services.AddScoped<IWidgetRepository, WidgetRepository>();


        services.AddScoped<IUserAccountService, UserAccountService>();

        services.AddScoped<IUserAccountTokenService, UserAccountTokenService>();

        services.AddSingleton<IEmailConfirmationLinkBuilder, EmailConfirmationLinkBuilder>();

        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection("Smtp"))
            .Validate(options => !string.IsNullOrWhiteSpace(options.Host)
                && Uri.CheckHostName(options.Host) != UriHostNameType.Unknown,
                "Smtp:Host must be a host name or IP address.")
            .Validate(options => options.Port is >= 1 and <= 65535,
                "Smtp:Port must be between 1 and 65535.")
            .Validate(options => Enum.IsDefined(options.EncryptionMode),
                "Smtp:EncryptionMode must be None, StartTls or SslOnConnect.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.FromEmail)
                && new EmailAddressAttribute().IsValid(options.FromEmail)
                && MailboxAddress.TryParse(options.FromEmail, out var address)
                && address.Address == options.FromEmail,
                "Smtp:FromEmail must be a valid email address.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.FromName),
                "Smtp:FromName is required.")
            .Validate(options => string.IsNullOrWhiteSpace(options.Username)
                == string.IsNullOrWhiteSpace(options.Password),
                "SMTP username and password must be provided together.")
            .Validate(options => options.EncryptionMode != SmtpEncryptionMode.None
                || string.IsNullOrWhiteSpace(options.Username),
                "SMTP authentication requires TLS encryption.")
            .Validate<IHostEnvironment>((options, environment) =>
                options.EncryptionMode != SmtpEncryptionMode.None
                || (environment.IsDevelopment() && options.AllowUnencryptedInDevelopment),
                "Unencrypted SMTP is allowed only when explicitly enabled in Development.")
            .Validate(_ => configuration["Smtp:UseSsl"] is null,
                "Smtp:UseSsl is no longer supported. Configure Smtp:EncryptionMode instead.")
            .ValidateOnStart();

        services.AddScoped<DuckDbCsvImporter>();

        services.AddScoped<IImportExecutor>(provider => provider.GetRequiredService<DuckDbCsvImporter>());

        services.AddScoped<ICsvImportPreviewReader, DuckDbCsvPreviewReader>();

        services.AddOptions<XlsxResourceOptions>()
            .Bind(configuration.GetSection("XlsxResources"))
            .Validate(options => options.IsValid(),
                "XlsxResources limits must be positive and MaxCellTextUnits cannot exceed 32767.")
            .ValidateOnStart();

        services.AddScoped<XlsxWorkbookReader>();
        services.AddScoped<XlsxWorksheetPreviewReader>();

        services.AddOptions<ImportAnalysisOptions>()
            .Bind(configuration.GetSection("ImportDiagnostics"))
            .Validate(o => o.IndexBytes is >= 0 and <= 1073741824 && o.Slots is >= 1 and <= 128
                && o.OwnerSlots >= 1 && o.OwnerSlots <= o.Slots && o.RetentionMinutes is >= 1 and <= 60)
            .ValidateOnStart();
        services.AddScoped<ImportAnalysisContext>();
        services.AddSingleton<ImportAnalysisRegistry>();
        services.AddHostedService(provider => provider.GetRequiredService<ImportAnalysisRegistry>());

        services.AddScoped<XlsxWorkbookValidator>();

        services.AddScoped<XlsxParquetWriter>();

        services.AddScoped<IImportExecutor, DuckDbXlsxImporter>();

        services.AddScoped<XlsxImportSessionReader>();

        services.AddScoped<IXlsxImportSessionReader>(provider => provider.GetRequiredService<XlsxImportSessionReader>());

        services.AddScoped<IXlsxImportValidator>(provider => provider.GetRequiredService<XlsxImportSessionReader>());

        services.AddScoped<DuckDbCsvImportValidator>();
        services.AddScoped<ICsvImportValidator>(provider => provider.GetRequiredService<DuckDbCsvImportValidator>());

        services.AddScoped<IImportSessionConfirmationStore, ImportSessionConfirmationStore>();

        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<ImportJobOptions>()
            .Bind(configuration.GetSection("ImportJobs"))
            .Validate(options => options.MaxConcurrentImports is >= 1 and <= 8,
                "ImportJobs:MaxConcurrentImports must be between 1 and 8.")
            .Validate(options => options.DuckDbThreads is >= 1 and <= 4,
                "ImportJobs:DuckDbThreads must be between 1 and 4 per import.")
            .Validate(options => options.DuckDbMemoryLimitMb is >= 16 and <= 4096,
                "ImportJobs:DuckDbMemoryLimitMb must be between 16 and 4096 MiB per import.")
            .Validate(options => options.DuckDbMaxTempDirectorySizeMb is >= 0 and <= 16384,
                "ImportJobs:DuckDbMaxTempDirectorySizeMb must be between 0 and 16384 MiB per import.")
            .Validate(options => options.LeaseDuration >= TimeSpan.FromSeconds(3)
                && options.LeaseDuration <= TimeSpan.FromHours(1),
                "ImportJobs:LeaseDuration must be between 3 seconds and 1 hour.")
            .Validate(options => options.HeartbeatInterval >= TimeSpan.FromSeconds(1)
                && options.HeartbeatInterval <= options.LeaseDuration / 3,
                "ImportJobs:HeartbeatInterval must be at least 1 second and at most one third of LeaseDuration.")
            .Validate(options => options.MaxAttempts is >= 1 and <= 100,
                "ImportJobs:MaxAttempts must be between 1 and 100.")
            .ValidateOnStart();

        services.AddScoped<ImportJobProcessor>();

        services.AddSingleton<ImportJobRecoveryService>();

        services.AddScoped<IDatasetQueryReader, DuckDbDatasetQueryReader>();

        services.AddScoped<IEmailSender, SmtpEmailSender>();

        services.AddScoped<IStorageCleanupQueue, StorageCleanupQueue>();

        services.AddScoped<IDatasetDeletionStore, DatasetDeletionStore>();

        services.AddScoped<IOwnerWriteTransactionFactory, OwnerWriteTransactionFactory>();

        services.AddScoped<StorageCleanupProcessor>();


        var cleanupWorkerEnabled = configuration.GetValue(
            "StorageCleanup:WorkerEnabled",
            true
        );

        if (cleanupWorkerEnabled)
        {
            services.AddHostedService<StorageCleanupWorker>();
        }

        var workerEnabled = configuration.GetValue(
            "ImportJobs:WorkerEnabled",
            true
        );

        if (workerEnabled)
        {
            services.AddHostedService<ImportJobWorker>();
            services.AddHostedService(serviceProvider =>
                serviceProvider.GetRequiredService<ImportJobRecoveryService>());
        }

        return services;
    }
}
