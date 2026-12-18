using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobSeekerAutoSource.Pages.Account;

// Only an authenticated user can access the sign-out form.
[Authorize]
public sealed class LogoutModel(SignInManager<IdentityUser> signIn) : PageModel
{
    public async Task<IActionResult> OnPostAsync()
    {
        await signIn.SignOutAsync(); // Remove the authenticated session cookie.
        return LocalRedirect("/Account/Login"); // Start a fresh sign-in page and discard the circuit.
    }
}
