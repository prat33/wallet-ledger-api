using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Wallet.Api.Errors;
using Wallet.Api.RateLimiting;
using Wallet.Api.Realtime;
using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "Wallet & Ledger API";
    document.Info.Description = "Double-entry wallet ledger. Amounts are in minor units (paise, cents).";
    return Task.CompletedTask;
}));

builder.Services.AddApplication();
builder.Services.AddInfrastructure();

builder.Services
    .AddSignalR()
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddHostedService<RealtimeEventsService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "Wallet & Ledger API"));
}

// Convenient for local runs and Docker Compose. A production deploy would run migrations as a
// separate release step (a migration bundle) instead of on every app start.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.MigrateAsync();
}

// The dashboard's static build (dashboard/ → wwwroot). Absent when the API runs without it.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseRouting();
// After routing (so the endpoint and its [MoneyMovement] marker are known), before the controller runs.
app.UseMiddleware<MoneyMovementRateLimitMiddleware>();

app.MapControllers();
app.MapHub<WalletHub>(WalletHub.Path);

await app.RunAsync();

// Lets the integration tests reference the entry point with WebApplicationFactory<Program>.
public partial class Program;
