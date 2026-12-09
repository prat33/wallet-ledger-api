using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Auth;
using Wallet.Application.Common;
using Wallet.Domain;

namespace Wallet.Api.Errors;

/// <summary>
/// Maps known exceptions to RFC 9457 ProblemDetails responses. Each one carries a stable
/// "code" extension that clients can switch on. Anything unknown falls through to a plain 500,
/// so internal details never leak to clients.
/// </summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        (int Status, string Code, string Title)? mapped = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "not-found", "Resource not found"),
            DomainException e => (StatusCodes.Status422UnprocessableEntity, e.Code, "Business rule violated"),
            IdempotencyKeyReusedException => (StatusCodes.Status422UnprocessableEntity, "idempotency-key-reused",
                "Idempotency key reused"),
            ConcurrencyConflictException or DuplicateIdempotencyKeyException => (StatusCodes.Status409Conflict,
                "concurrency-conflict", "Concurrent update, retry the request"),
            EmailAlreadyRegisteredException => (StatusCodes.Status409Conflict, "email-taken", "Email already registered"),
            InvalidCredentialsException => (StatusCodes.Status401Unauthorized, "invalid-credentials", "Sign-in failed"),
            _ => null,
        };

        if (mapped is not { } m)
            return false;

        httpContext.Response.StatusCode = m.Status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = m.Status,
                Title = m.Title,
                Detail = exception.Message,
                Extensions = { ["code"] = m.Code },
            },
        });
    }
}
