using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed record PublicUserProfile(Guid Id, string Username, string DisplayName, string Bio, DateTime CreatedAt);
public sealed record PrivateUserProfile(Guid Id, string Username, string DisplayName, string Email, string Bio, DateTime CreatedAt);

public sealed partial class AccountService(IDbContextFactory<AppDbContext> dbFactory)
{
    private static readonly EmailAddressAttribute EmailValidator = new();
    private readonly PasswordHasher<UserAccount> _passwordHasher = new();

    [GeneratedRegex("^[a-zA-Z0-9_.-]{3,40}$")]
    private static partial Regex UsernameRegex();

    public async Task<(bool Success, string? Error, UserAccount? User)> RegisterAsync(
        string username,
        string displayName,
        string email,
        string password,
        CancellationToken ct = default)
    {
        var trimmedUser = username?.Trim() ?? string.Empty;
        if (!UsernameRegex().IsMatch(trimmedUser))
        {
            return (false, "Username must be 3–40 characters (letters, numbers, _, -, .).", null);
        }

        var trimmedEmail = email?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedEmail) || trimmedEmail.Length > 254 || !EmailValidator.IsValid(trimmedEmail) || !trimmedEmail.Contains('.'))
        {
            return (false, "Please enter a valid email address.", null);
        }

        var trimmedDisplay = string.IsNullOrWhiteSpace(displayName)
            ? trimmedUser
            : displayName.Trim();
        if (trimmedDisplay.Length > 80)
        {
            return (false, "Display name must be 80 characters or fewer.", null);
        }

        if (string.IsNullOrEmpty(password) || password.Length < 8 || !password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            return (false, "Password must be at least 8 characters and include a letter and a number.", null);
        }

        var normalized = trimmedUser.ToLowerInvariant();
        var normalizedEmail = trimmedEmail.ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var exists = await db.Users.AnyAsync(u => u.NormalizedUsername == normalized, ct);
        if (exists)
        {
            return (false, "That username is already taken.", null);
        }

        var emailExists = await db.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail, ct);
        if (emailExists)
        {
            return (false, "An account with that email already exists.", null);
        }

        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            Username = trimmedUser,
            NormalizedUsername = normalized,
            DisplayName = trimmedDisplay,
            Email = trimmedEmail,
            NormalizedEmail = normalizedEmail,
            CreatedAt = DateTime.UtcNow
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, password);

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        return (true, null, user);
    }

    public async Task<(bool Success, string? Error, UserAccount? User)> AuthenticateAsync(
        string username,
        string password,
        CancellationToken ct = default)
    {
        var normalized = username?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(password))
        {
            return (false, "Username and password are required.", null);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUsername == normalized, ct);
        if (user is null)
        {
            return (false, "Invalid username or password.", null);
        }

        var verification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            return (false, "Invalid username or password.", null);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, password);
            await db.SaveChangesAsync(ct);
        }

        return (true, null, user);
    }

    public static ClaimsPrincipal BuildClaimsPrincipal(UserAccount user)
    {
        ArgumentNullException.ThrowIfNull(user);

        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.GivenName, user.DisplayName)
        ];

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    public async Task<PrivateUserProfile?> GetPrivateProfileAsync(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new PrivateUserProfile(u.Id, u.Username, u.DisplayName, u.Email, u.Bio, u.CreatedAt))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PublicUserProfile?> GetPublicProfileByUsernameAsync(string username, CancellationToken ct = default)
    {
        var normalized = username?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Users
            .AsNoTracking()
            .Where(u => u.NormalizedUsername == normalized)
            .Select(u => new PublicUserProfile(u.Id, u.Username, u.DisplayName, u.Bio, u.CreatedAt))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<(bool Success, string? Error, PrivateUserProfile? Profile)> UpdateProfileAsync(
        Guid userId,
        string displayName,
        string bio,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return (false, "Sign in to update your profile.", null);
        }

        var trimmedDisplay = displayName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedDisplay) || trimmedDisplay.Length > 80)
        {
            return (false, "Display name must be between 1 and 80 characters.", null);
        }

        var trimmedBio = bio?.Trim() ?? string.Empty;
        if (trimmedBio.Length > 240)
        {
            return (false, "Bio must be 240 characters or fewer.", null);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return (false, "Account not found.", null);
        }

        user.DisplayName = trimmedDisplay;
        user.Bio = trimmedBio;
        await db.SaveChangesAsync(ct);

        return (true, null, new PrivateUserProfile(user.Id, user.Username, user.DisplayName, user.Email, user.Bio, user.CreatedAt));
    }
}
