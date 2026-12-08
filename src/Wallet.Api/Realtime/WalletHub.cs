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
/// group, so a balance change is sent only to the connections watching that account.
/// </summary>
public sealed class WalletHub(IWalletDbContext db) : Hub<IWalletClient>
{
    public const string Path = "/hubs/wallet";

    public static string GroupFor(Guid accountId) => $"account:{accountId}";

    public async Task Watch(Guid accountId)
    {
        var exists = await db.Accounts.AsNoTracking()
            .AnyAsync(a => a.Id == accountId && a.Type == AccountType.Customer, Context.ConnectionAborted);
        if (!exists)
            throw new HubException($"Account {accountId} was not found.");

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(accountId), Context.ConnectionAborted);
    }

    public Task Unwatch(Guid accountId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(accountId), Context.ConnectionAborted);
}
