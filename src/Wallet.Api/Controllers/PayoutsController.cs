using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Wallet.Api.Contracts;
using Wallet.Api.RateLimiting;
using Wallet.Application.Idempotency;
using Wallet.Application.Payouts;

namespace Wallet.Api.Controllers;

[ApiController]
[Produces("application/json")]
public sealed class PayoutsController(PayoutService payouts) : ControllerBase
{
    /// <summary>
    /// Requests a payout to an outside bank. The funds are reserved immediately and the request
    /// returns 202; a background worker talks to the bank. Poll the Location URL for the outcome.
    /// </summary>
    [HttpPost("api/accounts/{accountId:guid}/payouts")]
    [MoneyMovement]
    [ProducesResponseType<PayoutDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<PayoutDto>> Create(
        Guid accountId,
        PayoutRequest request,
        [FromHeader(Name = Headers.IdempotencyKey), Required, StringLength(IdempotencyRecord.MaxClientKeyLength)] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var payout = await payouts.RequestAsync(accountId, request.Amount, request.Destination, idempotencyKey,
            cancellationToken);
        return AcceptedAtAction(nameof(Get), new { id = payout.Id }, payout);
    }

    /// <summary>Current state of a payout: Pending, Completed or Reversed.</summary>
    [HttpGet("api/payouts/{id:guid}")]
    [ProducesResponseType<PayoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<PayoutDto> Get(Guid id, CancellationToken cancellationToken) =>
        payouts.GetAsync(id, cancellationToken);
}
