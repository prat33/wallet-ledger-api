using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Domain;

namespace Wallet.Application.Auth;

/// <summary>Who is making the current request. The API fills it from the validated access token.</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }
}

/// <summary>Used outside a request (the worker), where nobody is signed in.</summary>
public sealed class NoCurrentUser : ICurrentUser
{
    public Guid? UserId => null;
}

public static class CurrentUserExtensions
{
    /// <summary>
    /// The signed-in user's id. Every API endpoint except sign-up and sign-in requires a valid
    /// token, so reaching this without one is a wiring bug, not a client error.
    /// </summary>
    public static Guid RequireUserId(this ICurrentUser user) =>
        user.UserId ?? throw new InvalidOperationException("This operation needs a signed-in user.");
}

/// <summary>Port for password hashing; Infrastructure implements it with ASP.NET Core Identity's PBKDF2 hasher.</summary>
public interface IPasswordHashing
{
    string Hash(string password);

    PasswordCheck Verify(string hash, string password);
}

public enum PasswordCheck
{
    Failed,
    Success,

    /// <summary>Correct, but hashed with older settings; store a fresh hash.</summary>
    SuccessRehashNeeded,
}

public sealed record UserDto(Guid Id, string Email, string DisplayName, DateTimeOffset CreatedAt)
{
    public static UserDto From(User user) => new(user.Id, user.Email, user.DisplayName, user.CreatedAt);
}

public sealed class EmailAlreadyRegisteredException(Exception? inner = null)
    : Exception("An account with this email already exists.", inner);

/// <summary>Deliberately vague: it doesn't say whether the email or the password was wrong.</summary>
public sealed class InvalidCredentialsException() : Exception("Email or password is incorrect.");

public sealed class AuthService(IWalletDbContext db, IPasswordHashing passwords, TimeProvider clock)
{
    // Verified when the email is unknown, so a failed sign-in takes as long either way and its
    // timing doesn't reveal which emails are registered.
    private static string? _dummyHash;

    public async Task<UserDto> RegisterAsync(
        string email, string displayName, string password, CancellationToken cancellationToken)
    {
        var user = User.Register(email, displayName, password, passwords.Hash, clock.GetUtcNow());

        if (await db.Users.AnyAsync(u => u.Email == user.Email, cancellationToken))
            throw new EmailAlreadyRegisteredException();

        db.Users.Add(user);
        // A concurrent sign-up with the same email hits the unique index; Infrastructure turns
        // that into EmailAlreadyRegisteredException too.
        await db.SaveChangesAsync(cancellationToken);
        return UserDto.From(user);
    }

    public async Task<UserDto> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        var normalized = User.NormalizeEmail(email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalized, cancellationToken);

        var check = passwords.Verify(user?.PasswordHash ?? (_dummyHash ??= passwords.Hash(Guid.NewGuid().ToString())),
            password);
        if (user is null || check == PasswordCheck.Failed)
            throw new InvalidCredentialsException();

        if (check == PasswordCheck.SuccessRehashNeeded)
        {
            user.ReplacePasswordHash(passwords.Hash(password));
            await db.SaveChangesAsync(cancellationToken);
        }

        return UserDto.From(user);
    }

    public async Task<UserDto> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        UserDto.From(await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken));
}
