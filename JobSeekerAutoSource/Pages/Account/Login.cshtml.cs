using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobSeekerAutoSource.Pages.Account;

// The sign-in manager verifies the Identity password hash and applies lockout rules.
public sealed class LoginModel(SignInManager<IdentityUser> signIn) : PageModel
{
    [BindProperty] public LoginInput Input { get; set; } = new(); // Bind the submitted credentials.
    public class LoginInput
    {
        [Required, EmailAddress] public string Email { get; set; } = ""; // Login identifier.
        [Required, DataType(DataType.Password)] public string Password { get; set; } = ""; // Password is never persisted by this page.
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page(); // Show validation errors before checking credentials.
        var result = await signIn.PasswordSignInAsync(Input.Email.Trim(), Input.Password, false, lockoutOnFailure: true); // Use Identity's secure sign-in.
        if (result.Succeeded) return LocalRedirect("/"); // Dashboard guides incomplete onboarding.
        ModelState.AddModelError("", "Sign-in failed. Check your credentials or try again later."); // Avoid revealing account existence.
        return Page();
    }
}
