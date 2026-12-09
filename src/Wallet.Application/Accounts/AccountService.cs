using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Auth;
using Wallet.Application.Common;
using Wallet.Application.Notifications;
using Wallet.Domain;

namespace Wallet.Application.Accounts;

public sealed record AccountDto(Guid Id, string OwnerName, string Currency, long Balance, DateTimeOffset CreatedAt)
{
    public static AccountDto From(Account account) =>
        new(account.Id, account.OwnerName, account.Currency, account.Balance, account.CreatedAt);
}

public sealed record HistoryItemDto(Guid TransactionId, TransactionType Type, long Amount, DateTimeOffset CreatedAt);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);

public sealed class AccountService(IWalletDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public async Task<AccountDto> OpenAsync(string ownerName, string currency, CancellationToken cancellationToken)
    {
        var account = Account.OpenCustomer(currentUser.RequireUserId(), ownerName, currency, clock.GetUtcNow());
        db.Accounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);
        return AccountDto.From(account);
    }

    public async Task<AccountDto> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var account = await FindOwnedAsync(id, cancellationToken);
        return AccountDto.From(account);
    }

    /// <summary>The signed-in user's accounts, oldest first.</summary>
    public async Task<IReadOnlyList<AccountDto>> ListMineAsync(CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        return await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == userId && a.Type == AccountType.Customer)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new AccountDto(a.Id, a.OwnerName, a.Currency, a.Balance, a.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Newest first. Entry ids come from a database sequence, so ordering by id is stable even
    /// when two entries share a timestamp. Offset paging keeps the API simple; a keyset cursor
    /// would be the next step for very long histories.
    /// </summary>
    public async Task<PagedResult<HistoryItemDto>> GetHistoryAsync(
        Guid accountId, int page, int pageSize, CancellationToken cancellationToken)
    {
        await FindOwnedAsync(accountId, cancellationToken);

        var entries = db.Entries.AsNoTracking().Where(e => e.AccountId == accountId);
        var total = await entries.LongCountAsync(cancellationToken);

        var items = await (
                from entry in entries
                join transaction in db.Transactions on entry.TransactionId equals transaction.Id
                orderby entry.Id descending
                select new HistoryItemDto(transaction.Id, transaction.Type, entry.Amount, entry.CreatedAt))
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<HistoryItemDto>(items, page, pageSize, total);
    }

    /// <summary>Newest first. Built asynchronously by the worker, so it can lag a moment behind the ledger.</summary>
    public async Task<IReadOnlyList<NotificationDto>> GetNotificationsAsync(
        Guid accountId, int limit, CancellationToken cancellationToken)
    {
        await FindOwnedAsync(accountId, cancellationToken);

        return await db.Notifications.AsNoTracking()
            .Where(n => n.AccountId == accountId)
            .OrderByDescending(n => n.Id)
            .Take(limit)
            .Select(n => new NotificationDto(n.Id, n.Kind, n.Amount, n.Text, n.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Someone else's account answers 404, exactly like one that doesn't exist, so ids can't be
    /// probed to learn which accounts exist.
    /// </summary>
    private async Task<Account> FindOwnedAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = currentUser.RequireUserId();
        return await db.Accounts.AsNoTracking()
                   .SingleOrDefaultAsync(a => a.Id == id && a.Type == AccountType.Customer && a.OwnerId == userId,
                       cancellationToken)
               ?? throw new NotFoundException("Account", id);
    }
}
