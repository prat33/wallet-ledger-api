using System.Collections.Concurrent;

namespace Wallet.FakeBank;

/// <summary>
/// A stand-in for an outside bank's payout API, used in local runs, Docker Compose and tests.
/// It behaves like a well-designed real one: idempotent on the Idempotency-Key header, it
/// sometimes fails transiently (503), and it definitively rejects some payouts (422).
/// Test hooks by destination: "REJECT..." is always refused; "FLAKY..." fails twice with 503 first.
/// </summary>
public sealed class FakeBankOptions
{
    /// <summary>Share of requests answered with 503, to exercise retries (0..1).</summary>
    public double TransientFailureRate { get; set; }
}

public sealed record PayoutRequest(Guid PayoutId, long Amount, string Currency, string Destination);

public sealed class BankPayout(PayoutRequest request, string? reference, string? rejection)
{
    public PayoutRequest Request { get; } = request;
    public string? Reference { get; } = reference;
    public string? Rejection { get; } = rejection;

    /// <summary>How many times this payout was requested, including retries and failed attempts.</summary>
    public int RequestCount;
}

public static class FakeBankApp
{
    public static WebApplication Build(string[] args, IDictionary<string, string?>? overrides = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (overrides is not null)
            builder.Configuration.AddInMemoryCollection(overrides);
        builder.Services.Configure<FakeBankOptions>(builder.Configuration.GetSection("FakeBank"));

        var app = builder.Build();
        var payouts = new ConcurrentDictionary<string, BankPayout>();
        var attempts = new ConcurrentDictionary<string, int>();

        app.MapPost("/payouts", (
            PayoutRequest request,
            [Microsoft.AspNetCore.Mvc.FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
            Microsoft.Extensions.Options.IOptions<FakeBankOptions> options) =>
        {
            var attempt = attempts.AddOrUpdate(idempotencyKey, 1, (_, n) => n + 1);
            var settings = options.Value;

            var flaky = request.Destination.StartsWith("FLAKY", StringComparison.OrdinalIgnoreCase) && attempt <= 2;
            if (flaky || Random.Shared.NextDouble() < settings.TransientFailureRate)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            // GetOrAdd makes the decision once per key: a repeated request gets the original answer
            // and never sends the money a second time.
            var payout = payouts.GetOrAdd(idempotencyKey, _ =>
                request.Destination.StartsWith("REJECT", StringComparison.OrdinalIgnoreCase)
                    ? new BankPayout(request, null, "Destination account is closed")
                    : new BankPayout(request, $"FB-{Guid.NewGuid():N}"[..15].ToUpperInvariant(), null));
            Interlocked.Increment(ref payout.RequestCount);

            return payout.Rejection is null
                ? Results.Ok(new { reference = payout.Reference })
                : Results.UnprocessableEntity(new { reason = payout.Rejection });
        });

        // Lets tests (and curious humans) see what the bank actually did.
        app.MapGet("/payouts", () => payouts.Values.Select(p => new
        {
            p.Request.PayoutId,
            p.Request.Amount,
            p.Request.Currency,
            p.Request.Destination,
            p.Reference,
            p.Rejection,
            p.RequestCount,
            Attempts = attempts.GetValueOrDefault(p.Request.PayoutId.ToString()),
        }));

        return app;
    }
}

internal static class EntryPoint
{
    public static void Main(string[] args) => FakeBankApp.Build(args).Run();
}
