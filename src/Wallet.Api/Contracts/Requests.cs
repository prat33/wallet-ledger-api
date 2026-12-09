using System.ComponentModel.DataAnnotations;
using Wallet.Domain;

namespace Wallet.Api.Contracts;

/// <summary>Opens a customer wallet.</summary>
/// <param name="OwnerName">Display name of the account holder.</param>
/// <param name="Currency">ISO 4217 code: INR, USD, EUR or GBP.</param>
public sealed record OpenAccountRequest(
    [Required, StringLength(Account.MaxOwnerNameLength, MinimumLength = 1)] string OwnerName,
    [Required, RegularExpression("^[A-Z]{3}$", ErrorMessage = "Currency must be a 3-letter upper-case ISO code.")]
    string Currency);

/// <summary>A deposit or withdrawal.</summary>
/// <param name="Amount">Amount in minor units (paise, cents). 1050 = 10.50.</param>
public sealed record AmountRequest(
    [Range(1, long.MaxValue, ErrorMessage = "Amount must be a positive number of minor units.")] long Amount);

/// <summary>Moves money between two customer accounts in the same currency.</summary>
/// <param name="FromAccountId">Account to debit.</param>
/// <param name="ToAccountId">Account to credit.</param>
/// <param name="Amount">Amount in minor units (paise, cents).</param>
public sealed record TransferRequest(
    Guid FromAccountId,
    Guid ToAccountId,
    [Range(1, long.MaxValue, ErrorMessage = "Amount must be a positive number of minor units.")] long Amount);

/// <summary>Sends money to a bank account outside the system.</summary>
/// <param name="Amount">Amount in minor units (paise, cents).</param>
/// <param name="Destination">Bank account or UPI id. Destinations starting with "REJECT" are refused by the demo bank.</param>
public sealed record PayoutRequest(
    [Range(1, long.MaxValue, ErrorMessage = "Amount must be a positive number of minor units.")] long Amount,
    [Required, StringLength(Payout.MaxDestinationLength, MinimumLength = 1)] string Destination);

/// <summary>Signs up a new user.</summary>
/// <param name="Email">Used to sign in. Case doesn't matter.</param>
/// <param name="DisplayName">Shown in the dashboard.</param>
/// <param name="Password">At least 8 characters.</param>
public sealed record RegisterRequest(
    [Required, StringLength(User.MaxEmailLength)] string Email,
    [Required, StringLength(User.MaxDisplayNameLength, MinimumLength = 1)] string DisplayName,
    [Required, StringLength(128, MinimumLength = User.MinPasswordLength)] string Password);

/// <summary>Signs in.</summary>
public sealed record LoginRequest([Required] string Email, [Required] string Password);
