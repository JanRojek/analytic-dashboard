using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using AnalyticDashboard.Api.Auth;
using AnalyticDashboard.Api.Contracts.Widgets;
using AnalyticDashboard.Api.Development;
using AnalyticDashboard.Api.Endpoints;
using AnalyticDashboard.Application.Analytics.QueryDataset;
using AnalyticDashboard.Application.Auth.CompleteRegistration;
using AnalyticDashboard.Application.Auth.ConfirmEmail;
using AnalyticDashboard.Application.Auth.CurrentUser;
using AnalyticDashboard.Application.Auth.Email;
using AnalyticDashboard.Application.Auth.ForgotPassword;
using AnalyticDashboard.Application.Auth.Login;
using AnalyticDashboard.Application.Auth.Logout;
using AnalyticDashboard.Application.Auth.Register;
using AnalyticDashboard.Application.Auth.RegistrationStatus;
using AnalyticDashboard.Application.Auth.ResendConfirmation;
using AnalyticDashboard.Application.Auth.ResetPassword;
using AnalyticDashboard.Application.Dashboards.CreateDashboard;
using AnalyticDashboard.Application.Dashboards.DeleteDashboard;
using AnalyticDashboard.Application.Dashboards.DuplicateDashboard;
using AnalyticDashboard.Application.Dashboards.RenameDashboard;
using AnalyticDashboard.Application.Dashboards.GetDashboardById;
using AnalyticDashboard.Application.Dashboards.GetDashboardSnapshot;
using AnalyticDashboard.Application.Dashboards.GetDashboards;
using AnalyticDashboard.Application.Datasets.DeleteDataset;
using AnalyticDashboard.Application.Datasets.GetDatasetById;
using AnalyticDashboard.Application.Datasets.GetDatasetUsage;
using AnalyticDashboard.Application.Datasets.RenameDataset;
using AnalyticDashboard.Application.Datasets.GetDatasetProfile;
using AnalyticDashboard.Application.Datasets.GetDatasetRows;
using AnalyticDashboard.Application.Datasets.GetDatasets;
using AnalyticDashboard.Application.Datasets.GetImportStatus;
using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Application.Widgets.GetWidgetData;
using AnalyticDashboard.Application.Widgets.GetWidgets;
using AnalyticDashboard.Application.Widgets.UpdateDashboardWidgets;
using AnalyticDashboard.Infrastructure.Auth.Email;
using AnalyticDashboard.Infrastructure.Data;
using AnalyticDashboard.Infrastructure.Identity;
using AnalyticDashboard.Infrastructure;

using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<StorageLeaseExceptionHandler>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(
        new JsonStringEnumConverter()
    );
});

builder.Services.AddSwaggerGen(options =>
{
    var defaultSchemaId = options.SchemaGeneratorOptions.SchemaIdSelector;

    options.CustomSchemaIds(type => type switch
    {
        _ when type == typeof(GetWidgetDataResponse) => "Success",
        _ when type == typeof(WidgetDataItemResponse) => "Item",
        _ => defaultSchemaId(type)
    });
});

builder.Services.AddAuthorization();

builder.Services.AddInfrastructure(
    builder.Configuration
);

builder.Services
    .AddIdentityCore<ApplicationUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.SignIn.RequireConfirmedEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version2;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services
    .AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("Default")!);

builder.Services.Configure<RouteHandlerOptions>(options =>
{
    options.ThrowOnBadRequest = false;
});

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.Zero;
});

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme =
            IdentityConstants.ApplicationScheme;

        options.DefaultSignInScheme =
            IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.ConfigureApplicationCookie(options =>
{
    var validatePrincipal = options.Events.OnValidatePrincipal;
    options.Events.OnValidatePrincipal = async context =>
    {
        await validatePrincipal(context);

        if (DashboardThumbnailEndpoints.IsThumbnailRead(context.HttpContext))
        {
            // Stamp validation can request a new cookie on every read. Sliding renewal is evaluated independently.
            context.ShouldRenew = false;
        }
    };

    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode =
            StatusCodes.Status401Unauthorized;

        if (DashboardThumbnailEndpoints.IsThumbnailRead(context.HttpContext))
        {
            context.Response.Headers.CacheControl = "private, no-store";
        }

        return Task.CompletedTask;
    };

    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode =
            StatusCodes.Status403Forbidden;

        if (DashboardThumbnailEndpoints.IsThumbnailRead(context.HttpContext))
        {
            context.Response.Headers.CacheControl = "private, no-store";
        }

        return Task.CompletedTask;
    };
});

builder.Services.AddScoped<GetDatasetsHandler>();
builder.Services.AddScoped<GetDatasetByIdHandler>();
builder.Services.AddScoped<GetDatasetUsageHandler>();
builder.Services.AddScoped<RenameDatasetHandler>();
builder.Services.AddScoped<DeleteDatasetHandler>();
builder.Services.AddScoped<ImportSessionService>();
builder.Services.AddScoped<ImportSessionPreviewHandler>();
builder.Services.AddScoped<XlsxImportSessionDiscoveryHandler>();
builder.Services.AddScoped<XlsxImportSessionPreviewHandler>();
builder.Services.AddScoped<XlsxImportSessionValidationHandler>();
builder.Services.AddScoped<GetImportSessionRawPreviewHandler>();
builder.Services.AddScoped<ImportSessionValidationHandler>();
builder.Services.AddScoped<GetDatasetProfileHandler>();
builder.Services.AddScoped<CreateDashboardHandler>();
builder.Services.AddScoped<RenameDashboardHandler>();
builder.Services.AddScoped<DuplicateDashboardHandler>();
builder.Services.AddScoped<GetDashboardsHandler>();
builder.Services.AddScoped<GetDashboardByIdHandler>();
builder.Services.AddScoped<DeleteDashboardHandler>();
builder.Services.AddScoped<GetWidgetsHandler>();
builder.Services.AddScoped<RegisterUserHandler>();
builder.Services.AddScoped<ConfirmEmailHandler>();
builder.Services.AddScoped<GetRegistrationStatusHandler>();
builder.Services.AddScoped<CompleteRegistrationHandler>();
builder.Services.AddScoped<LoginUserHandler>();
builder.Services.AddScoped<LogoutUserHandler>();
builder.Services.AddScoped<GetCurrentUserHandler>();
builder.Services.AddScoped<ResendConfirmationHandler>();
builder.Services.AddScoped<ForgotPasswordHandler>();
builder.Services.AddScoped<ResetPasswordHandler>();
builder.Services.AddScoped<QueryDatasetHandler>();
builder.Services.AddScoped<GetWidgetDataHandler>();
builder.Services.AddScoped<DatasetQueryExecutor>();
builder.Services.AddScoped<GetDatasetRowsHandler>();
builder.Services.AddScoped<GetImportStatusHandler>();
builder.Services.AddScoped<UpdateDashboardWidgetsHandler>();
builder.Services.AddScoped<GetDashboardSnapshotHandler>();

builder.Services.AddHttpContextAccessor();

builder.Services.AddScoped<IRegistrationSessionService, RegistrationSessionService>();
builder.Services.AddSingleton<IPasswordResetLinkBuilder, PasswordResetLinkBuilder>();

builder.Services.AddScoped<EmailConfirmationSender>();
builder.Services.AddScoped<PasswordResetEmailSender>();

builder.Services.AddAuthRateLimiting(builder.Configuration);
builder.Services.AddSingleton(_ => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
{
    PermitLimit = 4,
    QueueLimit = 0
}));

var app = builder.Build();

if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("DevSeed:Enabled"))
{
    await DevelopmentAccountSeeder.SeedAsync(
        app.Services,
        app.Configuration
    );
}

app.UseExceptionHandler();

app.UseHttpsRedirection();

app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health/db");

app.MapDatasetEndpoints();
app.MapImportSessionEndpoints();
app.MapDashboardEndpoints();
app.MapAuthEndpoints();
app.MapWidgetsEndpoints();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.Run();
