using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Wallet.Api.Contracts;
using Wallet.Api.RateLimiting;
using Wallet.Application.Accounts;
using Wallet.Application.Idempotency;
using Wallet.Application.Ledger;
using Wallet.Application.Notifications;

namespace Wallet.Api.Controllers;

[ApiController]
[Route("api/accounts")]
[Produces("application/json")]
public sealed class AccountsController(AccountService accounts, LedgerService ledger) : ControllerBase
{
    /// <summary>The signed-in user's accounts.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AccountDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<AccountDto>> List(CancellationToken cancellationToken) =>
        accounts.ListMineAsync(cancellationToken);

    /// <summary>Opens a new wallet for the signed-in user, with a zero balance.</summary>
    [HttpPost]
    [ProducesResponseType<AccountDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AccountDto>> Open(OpenAccountRequest request, CancellationToken cancellationToken)
    {
        var account = await accounts.OpenAsync(request.OwnerName, request.Currency, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = account.Id }, account);
    }

    /// <summary>Returns the account and its current balance.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<AccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<AccountDto> Get(Guid id, CancellationToken cancellationToken) =>
        accounts.GetAsync(id, cancellationToken);

    /// <summary>Lists the account's ledger entries, newest first.</summary>
    [HttpGet("{id:guid}/transactions")]
    [ProducesResponseType<PagedResult<HistoryItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<PagedResult<HistoryItemDto>> History(
        Guid id,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        accounts.GetHistoryAsync(id, page, pageSize, cancellationToken);

    /// <summary>Recent notifications for the account, newest first. Built by the worker from events.</summary>
    [HttpGet("{id:guid}/notifications")]
    [ProducesResponseType<IReadOnlyList<NotificationDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<IReadOnlyList<NotificationDto>> Notifications(
        Guid id,
        [FromQuery, Range(1, 100)] int limit = 20,
        CancellationToken cancellationToken = default) =>
        accounts.GetNotificationsAsync(id, limit, cancellationToken);

    /// <summary>Adds money to the account from outside the system.</summary>
    [HttpPost("{id:guid}/deposits")]
    [MoneyMovement]
    [ProducesResponseType<TransactionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TransactionDto>> Deposit(
        Guid id,
        AmountRequest request,
        [FromHeader(Name = Headers.IdempotencyKey), Required, StringLength(IdempotencyRecord.MaxClientKeyLength)] string idempotencyKey,
        CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created,
            await ledger.DepositAsync(id, request.Amount, idempotencyKey, cancellationToken));

    /// <summary>Takes money out of the account. Fails with 422 if the balance is too low.</summary>
    [HttpPost("{id:guid}/withdrawals")]
    [MoneyMovement]
    [ProducesResponseType<TransactionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TransactionDto>> Withdraw(
        Guid id,
        AmountRequest request,
        [FromHeader(Name = Headers.IdempotencyKey), Required, StringLength(IdempotencyRecord.MaxClientKeyLength)] string idempotencyKey,
        CancellationToken cancellationToken) =>
        StatusCode(StatusCodes.Status201Created,
            await ledger.WithdrawAsync(id, request.Amount, idempotencyKey, cancellationToken));
}
