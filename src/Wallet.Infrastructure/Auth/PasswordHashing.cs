using Microsoft.AspNetCore.Identity;
using Wallet.Application.Auth;

namespace Wallet.Infrastructure.Auth;

/// <summary>
/// ASP.NET Core Identity's hasher: PBKDF2 with HMAC-SHA512, a random salt per password and a high
/// iteration count, all versioned inside the stored string so the settings can be raised later.
/// Using the framework's implementation avoids hand-rolling crypto.
/// </summary>
internal sealed class PasswordHashing : IPasswordHashing
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object NoUser = new();

    public string Hash(string password) => Hasher.HashPassword(NoUser, password);

    public PasswordCheck Verify(string hash, string password) =>
        Hasher.VerifyHashedPassword(NoUser, hash, password) switch
        {
            PasswordVerificationResult.Success => PasswordCheck.Success,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
            _ => PasswordCheck.Failed,
        };
}
