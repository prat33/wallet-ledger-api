using System.Net;
using System.Net.Http.Json;
using Wallet.Application.Payouts;

namespace Wallet.Infrastructure.Payouts;

public sealed class PayoutProviderOptions
{
    public const string SectionName = "PayoutProvider";

    public string BaseUrl { get; set; } = "http://localhost:5139";
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Talks to the bank's payout API over HTTP. The payout id is sent as the Idempotency-Key, the
/// same pattern this API offers its own clients. Any answer other than a clear "accepted" or
/// "rejected" is reported as unavailable, which makes the processor retry later rather than guess.
/// </summary>
internal sealed class HttpPayoutProvider(HttpClient http) : IPayoutProvider
{
    public async Task<PayoutOutcome> SendAsync(PayoutInstruction instruction, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "payouts")
        {
            Content = JsonContent.Create(new
            {
                payoutId = instruction.PayoutId,
                amount = instruction.Amount,
                currency = instruction.Currency,
                destination = instruction.Destination,
            }),
        };
        request.Headers.Add("Idempotency-Key", instruction.PayoutId.ToString());

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                   && !cancellationToken.IsCancellationRequested)
        {
            throw new PayoutProviderUnavailableException($"Bank unreachable: {ex.Message}", ex);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    var accepted = await response.Content.ReadFromJsonAsync<BankReply>(cancellationToken);
                    return new PayoutOutcome.Accepted(accepted?.Reference
                                                      ?? throw new PayoutProviderUnavailableException("Bank reply had no reference."));
                case HttpStatusCode.UnprocessableEntity:
                    var rejected = await response.Content.ReadFromJsonAsync<BankReply>(cancellationToken);
                    return new PayoutOutcome.Rejected(rejected?.Reason ?? "Rejected by bank");
                default:
                    throw new PayoutProviderUnavailableException($"Bank answered {(int)response.StatusCode}.");
            }
        }
    }

    private sealed record BankReply(string? Reference, string? Reason);
}
