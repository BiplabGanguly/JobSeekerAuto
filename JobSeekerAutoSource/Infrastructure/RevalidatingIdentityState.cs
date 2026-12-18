using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;

namespace JobSeekerAutoSource.Infrastructure;

// Periodically invalidate a circuit if its identity account or security stamp no longer exists.
public sealed class RevalidatingIdentityState(ILoggerFactory logger, IServiceScopeFactory scopes) : RevalidatingServerAuthenticationStateProvider(logger)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(5); // Avoid holding authenticated circuits forever after account revocation.

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState state, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope(); // A fresh scope avoids sharing Identity's scoped EF context.
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>(); // Resolve the Identity service.
        var user = await manager.GetUserAsync(state.User); // Find the signed-in account.
        if (user is null) return false; // Missing account invalidates the circuit.
        if (!manager.SupportsUserSecurityStamp) return true; // Some stores have no stamp.
        var cookieStamp = state.User.FindFirstValue(manager.Options.ClaimsIdentity.SecurityStampClaimType); // Read the stamp from the principal.
        var currentStamp = await manager.GetSecurityStampAsync(user); // Check the current database stamp.
        return cookieStamp == currentStamp; // Only accept a still-valid identity.
    }
}
