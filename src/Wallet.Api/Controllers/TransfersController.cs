using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Wallet.Api.Contracts;
using Wallet.Api.RateLimiting;
using Wallet.Application.Idempotency;
using Wallet.Application.Ledger;

namespace Wallet.Api.Controllers;

[ApiController]
[Route("api/transfers")]
[Produces("application/json")]
public sealed class TransfersController(LedgerService ledger) : ControllerBase
{
    /// <summary>Moves money between two customer accounts atomically.</summary>
    [HttpPost]
    [MoneyMovement]
    [ProducesResponseType<TransactionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TransactionDto>> Create(
        TransferRequest request,
        [FromHeader(Name = Headers.IdempotencyKey), Required, StringLength(IdempotencyRecord.MaxClientKeyLength)] string idempotencyKey,
        CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created,
            await ledger.TransferAsync(request.FromAccountId, request.ToAccountId, request.Amount, idempotencyKey,
                cancellationToken));
}
