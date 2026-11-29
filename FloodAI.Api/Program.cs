using FloodAI.Api.Authentication;
using FloodAI.Api.Commands;
using FloodAI.Api.Community;
using FloodAI.Api.Controllers;
using FloodAI.Api.Middleware;
using FloodAI.Api.OpenApi;
using FloodAI.Business.Accounts;
using FloodAI.Business.Catalog;
using FloodAI.Business.Catalog.Admin;
using FloodAI.Business.Community;
using FloodAI.Business.Forecasting;
using FloodAI.Business.Follows;
using FloodAI.Business.Observations;
using FloodAI.Business.Weather;
using FloodAI.DataAccess;
using FloodAI.DataAccess.Entities;
using FloodAI.DataAccess.Observations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;

var command = args.FirstOrDefault();
var runCommand = command is VanUcObservationCommand.Name or VanUcForecastRegistrationCommand.Name or PromoteAdminCommand.Name or PublishForecastRegistryCommand.Name;
var builder = WebApplication.CreateBuilder(runCommand ? [] : args);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ForecastExceptionHandler>();
builder.Services.AddExceptionHandler<CatalogExceptionHandler>();
builder.Services.AddExceptionHandler<WeatherExceptionHandler>();
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi();
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("FloodAI");
if (builder.Configuration["Auth:DataProtectionKeysPath"] is { Length: > 0 } keysPath)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<PasswordResetTokens>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<PasswordResetEmailSender>();
builder.Services.AddAuthentication(AccountBearerHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, AccountBearerHandler>(AccountBearerHandler.SchemeName, _ => { });
builder.Services.AddAuthorization(options => options.AddPolicy(AreaModerationRequirement.Policy,
    policy => policy.RequireAuthenticatedUser().AddRequirements(new AreaModerationRequirement())));
builder.Services.AddScoped<IAuthorizationHandler, AreaModerationAuthorization>();
builder.Services.AddScoped<HydrologyCatalogService>();
builder.Services.AddScoped<AdminHydrologyCatalogService>();
builder.Services.AddScoped<AdminDataCatalogService>();
builder.Services.AddScoped<AdminForecastCatalogService>();
builder.Services.AddScoped<CommunityPostService>();
builder.Services.AddScoped<CommunityCommentsService>();
builder.Services.AddScoped<CommunityMediaService>();
builder.Services.AddScoped<CommunityModerationService>();
builder.Services.AddScoped<AreaModerationScope>();
builder.Services.AddScoped<AreaModeratorAssignmentService>();
builder.Services.AddScoped<FollowService>();
builder.Services.AddScoped<ForecastFollowService>();
builder.Services.AddSingleton<ICommunityMediaStore, LocalCommunityMediaStore>();
builder.Services.AddScoped<ObservationService>();
builder.Services.AddScoped<VanUcObservationStore>();
builder.Services.AddScoped<VanUcForecastObservations>();
builder.Services.AddScoped<HistoricalForecastService>();
builder.Services.AddScoped<ForecastModelRegistration>();
builder.Services.AddHttpClient<ForecastInferenceClient>(client =>
{
    var baseUrl = builder.Configuration["ForecastInference:BaseUrl"]
        ?? throw new InvalidOperationException("ForecastInference:BaseUrl is required.");
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton(new FlowForecastSnapshotStore(Path.GetFullPath(
    builder.Configuration["FlowForecast:SnapshotRoot"] ?? "App_Data/flow-forecast-snapshots",
    builder.Environment.ContentRootPath)));
builder.Services.AddOptions<DirectFlowOptions>()
    .BindConfiguration("FlowForecast")
    .Validate(options => options.IsValid(), "Invalid Direct Flow trend or freshness configuration.")
    .ValidateOnStart();
var registryPath = builder.Configuration["FlowForecast:RegistryPath"];
var databaseRegistry = builder.Configuration.GetValue<bool>("FlowForecast:UseDatabaseRegistry");
if (databaseRegistry)
{
    if (!string.IsNullOrWhiteSpace(registryPath))
        throw new InvalidOperationException("Choose one forecast registry source.");
    builder.Services.AddSingleton(PublishForecastRegistryCommand.Load);
}
else if (string.IsNullOrWhiteSpace(registryPath))
{
    builder.Services.AddSingleton(ForecastLocationRegistry.Default);
}
else
{
    using var registryStream = File.OpenRead(Path.GetFullPath(registryPath, builder.Environment.ContentRootPath));
    builder.Services.AddSingleton(ForecastLocationRegistry.Load(registryStream));
}
builder.Services.AddSingleton<GlofasDataProvider>();
builder.Services.AddSingleton<DirectFlowForecastService>();
builder.Services.AddHostedService<ForecastPrefetchService>();
builder.Services.AddHttpClient(DirectFlowForecastService.ClientName, client =>
{
    var baseUrl = (builder.Environment.IsDevelopment() ? builder.Configuration["FlowForecast:BaseUrl"] : null)
        ?? "https://flood-api.open-meteo.com/";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(8);
    client.MaxResponseContentBufferSize = 256 * 1024;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddOptions<WeatherCacheOptions>()
    .BindConfiguration("Weather:Cache")
    .Validate(options => options.IsValid(), "Weather cache durations are out of range or fresh time exceeds max age.")
    .ValidateOnStart();
builder.Services.AddSingleton<WeatherCache>();
builder.Services.AddScoped<WeatherService>();
builder.Services.AddHttpClient<OpenMeteoClient>(client =>
{
    var baseUrl = builder.Configuration["Weather:BaseUrl"] ?? "https://api.open-meteo.com/";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(HistoricalForecastApiConvention.RateLimitPolicy, PerClientRateLimit);
    options.AddPolicy(DirectFlowForecastsController.RateLimitPolicy, PerClientRateLimit);
    options.AddPolicy(AccountBearerHandler.RateLimitPolicy, PerClientRateLimit);
    options.AddPolicy(CommunityRequests.WritePolicy, PerClientRateLimit);
});
builder.Services.AddDbContext<FloodAiDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("FloodAI")));

var app = builder.Build();
if (runCommand)
{
    await using (app)
    {
        Environment.ExitCode = command switch
        {
            VanUcObservationCommand.Name => await VanUcObservationCommand.RunAsync(app.Services, args[1..]),
            VanUcForecastRegistrationCommand.Name => await VanUcForecastRegistrationCommand.RunAsync(app.Services, args[1..]),
            PublishForecastRegistryCommand.Name => await PublishForecastRegistryCommand.RunAsync(app.Services, args[1..]),
            _ => await PromoteAdminCommand.RunAsync(app.Services, args[1..])
        };
    }
    return;
}

if (databaseRegistry)
    _ = app.Services.GetRequiredService<ForecastLocationRegistry>();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();

static RateLimitPartition<string> PerClientRateLimit(HttpContext context) =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
