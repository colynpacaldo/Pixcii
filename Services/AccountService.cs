using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Pixcii.Data;
using Pixcii.Data.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace Pixcii.Services;

public sealed record PublicUserProfile(Guid Id, string Username, string DisplayName, string Bio, DateTime CreatedAt, string? AvatarDataUrl = null);
public sealed record PrivateUserProfile(Guid Id, string Username, string DisplayName, string Email, string Bio, DateTime CreatedAt, string? AvatarDataUrl = null);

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
            .Select(u => new PrivateUserProfile(u.Id, u.Username, u.DisplayName, u.Email, u.Bio, u.CreatedAt, u.AvatarDataUrl))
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
            .Select(u => new PublicUserProfile(u.Id, u.Username, u.DisplayName, u.Bio, u.CreatedAt, u.AvatarDataUrl))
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

        return (true, null, new PrivateUserProfile(user.Id, user.Username, user.DisplayName, user.Email, user.Bio, user.CreatedAt, user.AvatarDataUrl));
    }

    public async Task<(bool Success, string? Error, string? AvatarDataUrl)> UpdateAvatarAsync(
        Guid userId,
        byte[] imageBytes,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return (false, "Sign in to update your profile picture.", null);
        }

        if (imageBytes is null || imageBytes.Length == 0)
        {
            return (false, "Please choose an image file.", null);
        }

        string dataUrl;
        try
        {
            using var image = Image.Load(imageBytes);
            image.Mutate(ctx => ctx.Resize(new ResizeOptions
            {
                Size = new Size(128, 128),
                Mode = ResizeMode.Crop
            }));

            using var ms = new MemoryStream();
            await image.SaveAsPngAsync(ms, ct);
            dataUrl = $"data:image/png;base64,{Convert.ToBase64String(ms.ToArray())}";
        }
        catch (Exception)
        {
            return (false, "Could not read that image. Please choose a valid PNG, JPG, or WebP file.", null);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return (false, "Account not found.", null);
        }

        user.AvatarDataUrl = dataUrl;
        await db.SaveChangesAsync(ct);
        return (true, null, dataUrl);
    }

    public async Task<(bool Success, string? Error, UserAccount? User)> UpdateAccountCredentialsAsync(
        Guid userId,
        string currentPassword,
        string newUsername,
        string newEmail,
        string? newPassword,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return (false, "Sign in to update account settings.", null);
        }

        if (string.IsNullOrEmpty(currentPassword))
        {
            return (false, "Current password is required to save account changes.", null);
        }

        var trimmedUser = newUsername?.Trim() ?? string.Empty;
        if (!UsernameRegex().IsMatch(trimmedUser))
        {
            return (false, "Username must be 3–40 characters (letters, numbers, _, -, .).", null);
        }

        var trimmedEmail = newEmail?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedEmail) || trimmedEmail.Length > 254 || !EmailValidator.IsValid(trimmedEmail) || !trimmedEmail.Contains('.'))
        {
            return (false, "Please enter a valid email address.", null);
        }

        if (!string.IsNullOrEmpty(newPassword) && (newPassword.Length < 8 || !newPassword.Any(char.IsLetter) || !newPassword.Any(char.IsDigit)))
        {
            return (false, "New password must be at least 8 characters and include a letter and a number.", null);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return (false, "Account not found.", null);
        }

        var verification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword);
        if (verification == PasswordVerificationResult.Failed)
        {
            return (false, "Current password is incorrect.", null);
        }

        var normalizedUser = trimmedUser.ToLowerInvariant();
        if (!string.Equals(user.NormalizedUsername, normalizedUser, StringComparison.Ordinal))
        {
            var usernameTaken = await db.Users.AnyAsync(u => u.Id != userId && u.NormalizedUsername == normalizedUser, ct);
            if (usernameTaken)
            {
                return (false, "That username is already taken.", null);
            }

            user.Username = trimmedUser;
            user.NormalizedUsername = normalizedUser;
        }

        var normalizedEmail = trimmedEmail.ToLowerInvariant();
        if (!string.Equals(user.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
        {
            var emailTaken = await db.Users.AnyAsync(u => u.Id != userId && u.NormalizedEmail == normalizedEmail, ct);
            if (emailTaken)
            {
                return (false, "An account with that email already exists.", null);
            }

            user.Email = trimmedEmail;
            user.NormalizedEmail = normalizedEmail;
        }

        if (!string.IsNullOrEmpty(newPassword))
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, newPassword);
        }

        await db.SaveChangesAsync(ct);
        return (true, null, user);
    }

    public async Task<(bool Success, string? Error)> DeleteAccountAsync(Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            return (false, "Sign in to delete your account.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
        {
            return (false, "Account not found.");
        }

        var ownedProjects = await db.StudioProjects
            .Where(p => p.OwnerId == userId)
            .ToListAsync(ct);
        if (ownedProjects.Count > 0)
        {
            db.StudioProjects.RemoveRange(ownedProjects);
        }

        db.Users.Remove(user);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }
}
