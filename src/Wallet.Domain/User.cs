using System.Net.Mail;

namespace Wallet.Domain;

/// <summary>Someone who can sign in and own accounts.</summary>
public sealed class User
{
    public const int MaxEmailLength = 254;
    public const int MaxDisplayNameLength = 100;
    public const int MinPasswordLength = 8;

    // Used by EF Core when materialising rows.
    private User()
    {
        Email = null!;
        DisplayName = null!;
        PasswordHash = null!;
    }

    private User(Guid id, string email, string displayName, DateTimeOffset createdAt)
    {
        Id = id;
        Email = email;
        DisplayName = displayName;
        PasswordHash = string.Empty;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    /// <summary>Stored lower-cased, so sign-in and the unique index ignore case.</summary>
    public string Email { get; private set; }

    public string DisplayName { get; private set; }

    /// <summary>A salted, slow hash (PBKDF2). The password itself is never stored.</summary>
    public string PasswordHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static User Register(string email, string displayName, string password, Func<string, string> hashPassword,
        DateTimeOffset now)
    {
        var normalized = NormalizeEmail(email);
        if (normalized.Length > MaxEmailLength || !MailAddress.TryCreate(normalized, out var parsed) ||
            parsed.Address != normalized)
            throw new DomainException("invalid-email", "Enter a valid email address.");

        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > MaxDisplayNameLength)
            throw new DomainException("invalid-name",
                $"Name is required and must be at most {MaxDisplayNameLength} characters.");

        if (password.Length < MinPasswordLength)
            throw new DomainException("weak-password", $"Password must be at least {MinPasswordLength} characters.");

        var user = new User(Guid.CreateVersion7(now), normalized, displayName.Trim(), now);
        user.PasswordHash = hashPassword(password);
        return user;
    }

    /// <summary>Lets the sign-in upgrade an old hash (e.g. after raising the iteration count).</summary>
    public void ReplacePasswordHash(string hash) => PasswordHash = hash;
}
