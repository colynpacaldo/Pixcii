using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed partial class AccountService(IDbContextFactory<AppDbContext> dbFactory)
{
    private readonly PasswordHasher<UserAccount> _passwordHasher = new();

    [GeneratedRegex("^[a-zA-Z0-9_.-]{3,40}$")]
    private static partial Regex UsernameRegex();

    public async Task<(bool Success, string? Error, UserAccount? User)> RegisterAsync(
        string username,
        string displayName,
        string password,
        CancellationToken ct = default)
    {
        var trimmedUser = username?.Trim() ?? string.Empty;
        if (!UsernameRegex().IsMatch(trimmedUser))
        {
            return (false, "Username must be 3–40 characters (letters, numbers, _, -, .).", null);
        }

        var trimmedDisplay = string.IsNullOrWhiteSpace(displayName)
            ? trimmedUser
            : displayName.Trim();
        if (trimmedDisplay.Length > 80)
        {
            return (false, "Display name must be 80 characters or fewer.", null);
        }

        if (string.IsNullOrEmpty(password) || password.Length < 6)
        {
            return (false, "Password must be at least 6 characters.", null);
        }

        var normalized = trimmedUser.ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var exists = await db.Users.AnyAsync(u => u.NormalizedUsername == normalized, ct);
        if (exists)
        {
            return (false, "That username is already taken.", null);
        }

        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            Username = trimmedUser,
            NormalizedUsername = normalized,
            DisplayName = trimmedDisplay,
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
}
