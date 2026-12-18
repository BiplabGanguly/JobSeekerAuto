using System.Security.Claims;
using JobSeekerAutoSource.Application;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace JobSeekerAutoSource.Components;

// Pages obtain the owner from the trusted server authentication state, not query strings or editable forms.
public abstract class OwnedPage : ComponentBase
{
    [Inject] protected AuthenticationStateProvider Authentication { get; set; } = null!; // Current server-side authentication state.
    [Inject] protected CandidateWorkspace Workspace { get; set; } = null!; // Shared application service.
    protected async Task<string> OwnerAsync()
    {
        var principal = (await Authentication.GetAuthenticationStateAsync()).User; // Read current identity on every operation.
        return principal.Identity?.IsAuthenticated == true && principal.FindFirstValue(ClaimTypes.NameIdentifier) is string id
            ? id : throw new UnauthorizedAccessException("Sign in is required."); // Refuse to trust an anonymous caller.
    }
}
