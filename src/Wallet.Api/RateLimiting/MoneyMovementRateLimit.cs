using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Abstractions;

namespace Wallet.Api.RateLimiting;

/// <summary>Marks an endpoint that moves money; those share one rate limit per client.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MoneyMovementAttribute : Attribute;

/// <summary>
/// Applies the distributed (Redis) rate limit to endpoints marked <see cref="MoneyMovementAttribute"/>.
/// Clients are identified by user id once authenticated, otherwise by IP address.
/// </summary>
public sealed class MoneyMovementRateLimitMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IRateLimiter limiter, IProblemDetailsService problemDetails)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<MoneyMovementAttribute>() is null)
        {
            await next(context);
            return;
        }

        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var partition = userId is not null
            ? $"user:{userId}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        var decision = await limiter.AcquireAsync(partition, context.RequestAborted);
        context.Response.Headers["X-RateLimit-Limit"] = decision.Limit.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Remaining"] = decision.Remaining.ToString(CultureInfo.InvariantCulture);

        if (decision.Allowed)
        {
            await next(context);
            return;
        }

        var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds));
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = $"Limit of {decision.Limit} money-moving requests per window reached. Retry after {retryAfterSeconds}s.",
                Extensions = { ["code"] = "rate-limited" },
            },
        });
    }
}
