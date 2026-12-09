using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;
using Wallet.Api.Auth;
using Wallet.Api.Errors;
using Wallet.Api.Health;
using Wallet.Api.OpenApi;
using Wallet.Api.RateLimiting;
using Wallet.Api.Realtime;
using Wallet.Application;
using Wallet.Application.Auth;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Health;
using Wallet.Infrastructure.Logging;
using Wallet.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddWalletLogging(builder.Configuration, builder.Environment, "Wallet.Api");

builder.Services
    .AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<WalletOpenApiDocument>());

builder.Services.AddApplication();
builder.Services.AddInfrastructure();

// Authentication: short-lived JWT access tokens signed with a symmetric key.
builder.Services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName)
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton<TokenIssuer>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
    {
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Value.Issuer,
            ValidAudience = jwt.Value.Audience,
            IssuerSigningKey = jwt.Value.Key,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        bearer.Events = new JwtBearerEvents
        {
            // Browsers can't send headers when opening a WebSocket, so SignalR puts the token in
            // the query string. Accept it there for the hub only.
            OnMessageReceived = context =>
            {
                if (context.HttpContext.Request.Path.StartsWithSegments(WalletHub.Path) &&
                    context.Request.Query["access_token"] is [{ } token])
                    context.Token = token;
                return Task.CompletedTask;
            },
        };
    });

// Secure by default: every endpoint needs a signed-in user unless it opts out with [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services
    .AddSignalR()
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddHostedService<RealtimeEventsService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// One summary line per request (method, path, status, duration) instead of several framework lines.
app.UseSerilogRequestLogging(o =>
{
    o.GetLevel = (context, _, error) =>
        error is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
        : context.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
        : LogEventLevel.Information;
    o.EnrichDiagnosticContext = (diagnostics, context) =>
        diagnostics.Set("UserId", context.RequestServices.GetRequiredService<ICurrentUser>().UserId);
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "Wallet & Ledger API"));
}

// Convenient for local runs and Docker Compose. The Azure deployment runs migrations as a
// separate release step (a migration bundle) instead of on every app start.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.MigrateAsync();
}

// The dashboard's static build (dashboard/ → wwwroot), public like any web page; its data calls need a token.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
// After authentication (so limits are per user) and routing (so the endpoint's [RateLimited] marker is known).
app.UseMiddleware<RateLimitMiddleware>();

// Liveness: the process is up and serving; no dependency checks, so a database outage doesn't
// get every instance restarted. Readiness: PostgreSQL reachable (Redis/RabbitMQ only degrade it).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(HealthTags.Ready),
    ResponseWriter = HealthResponse.WriteAsync,
}).AllowAnonymous();

app.MapControllers();
app.MapHub<WalletHub>(WalletHub.Path);

await app.RunAsync();

// Lets the integration tests reference the entry point with WebApplicationFactory<Program>.
public partial class Program;
