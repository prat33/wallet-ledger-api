using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Application.Realtime;
using Wallet.Domain;

namespace Wallet.Api.Realtime;

/// <summary>Methods the server calls on connected dashboards.</summary>
public interface IWalletClient
{
    Task AccountUpdated(AccountUpdate update);
}

/// <summary>
/// Dashboards connect here and watch the accounts they show. Each watched account is a SignalR
/// group, so a balance change is sent only to the connections watching that account. Only the
/// owner may watch an account. Browsers can't set headers on WebSockets, so the access token
/// arrives in the query string (see Program.cs).
/// </summary>
[Authorize]
public sealed class WalletHub(IWalletDbContext db) : Hub<IWalletClient>
{
    public const string Path = "/hubs/wallet";

    public static string GroupFor(Guid accountId) => $"account:{accountId}";

    public async Task Watch(Guid accountId)
    {
        var userId = Guid.TryParse(Context.UserIdentifier, out var id) ? id : (Guid?)null;
        var exists = userId is not null && await db.Accounts.AsNoTracking()
            .AnyAsync(a => a.Id == accountId && a.Type == AccountType.Customer && a.OwnerId == userId,
                Context.ConnectionAborted);
        if (!exists)
            throw new HubException($"Account {accountId} was not found.");

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(accountId), Context.ConnectionAborted);
    }

    public Task Unwatch(Guid accountId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(accountId), Context.ConnectionAborted);
}
