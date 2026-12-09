using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Wallet.Api.Health;

/// <summary>
/// Writes the readiness result as JSON with one entry per dependency. Exception details are left
/// out: the endpoint is public, and the logs already have them.
/// </summary>
public static class HealthResponse
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            durationMs = (int)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.ToDictionary(
                e => e.Key,
                e => new { status = e.Value.Status.ToString(), description = e.Value.Description }),
        }, Json));
    }
}
