using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Abstractions;

namespace Wallet.Api.RateLimiting;

/// <summary>Puts an endpoint under the distributed rate limit. Endpoints with the same policy share one budget.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public abstract class RateLimitedAttribute(string policy) : Attribute
{
    public string Policy { get; } = policy;
}

/// <summary>Marks an endpoint that moves money; those share one rate limit per user.</summary>
public sealed class MoneyMovementAttribute() : RateLimitedAttribute("money");

/// <summary>Sign-up and sign-in share a separate budget per IP address, which slows password guessing.</summary>
public sealed class AuthAttemptAttribute() : RateLimitedAttribute("auth");

/// <summary>
/// Applies the distributed (Redis) rate limit to endpoints marked with a <see cref="RateLimitedAttribute"/>.
/// Clients are identified by user id once authenticated, otherwise by IP address.
/// </summary>
public sealed class RateLimitMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IRateLimiter limiter, IProblemDetailsService problemDetails)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RateLimitedAttribute>() is not { } limited)
        {
            await next(context);
            return;
        }

        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var partition = userId is not null
            ? $"{limited.Policy}:user:{userId}"
            : $"{limited.Policy}:ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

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
                Detail = $"Limit of {decision.Limit} requests per window reached. Retry after {retryAfterSeconds}s.",
                Extensions = { ["code"] = "rate-limited" },
            },
        });
    }
}
