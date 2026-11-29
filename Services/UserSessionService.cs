using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Pixcii.Services;

public sealed record AuthenticatedUser(Guid Id, string Username, string DisplayName);

public sealed class UserSessionService(AuthenticationStateProvider authStateProvider)
{
    public async Task<AuthenticatedUser?> GetCurrentUserAsync()
    {
        var state = await authStateProvider.GetAuthenticationStateAsync();
        return FromPrincipal(state.User);
    }

    public async Task<Guid?> GetCurrentUserIdAsync()
        => (await GetCurrentUserAsync())?.Id;

    public static AuthenticatedUser? FromPrincipal(ClaimsPrincipal? user)
    {
        if (user?.Identity is not { IsAuthenticated: true })
        {
            return null;
        }

        var idStr = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idStr, out var id) || id == Guid.Empty)
        {
            return null;
        }

        var username = user.FindFirstValue(ClaimTypes.Name) ?? string.Empty;
        var displayName = user.FindFirstValue(ClaimTypes.GivenName);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = username;
        }

        return new AuthenticatedUser(id, username, displayName);
    }
}
