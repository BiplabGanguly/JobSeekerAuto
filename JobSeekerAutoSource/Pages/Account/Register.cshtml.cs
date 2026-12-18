using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobSeekerAutoSource.Pages.Account;

// Identity handles hashing, normalization and user creation.
public sealed class RegisterModel(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn) : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new(); // Bind and validate the posted form.
    public class RegisterInput
    {
        [Required, EmailAddress, StringLength(255)] public string Email { get; set; } = ""; // Local login email.
        [Required, DataType(DataType.Password), StringLength(128, MinimumLength = 10)] public string Password { get; set; } = ""; // Validated by Identity too.
        [Required, DataType(DataType.Password), Compare(nameof(Password)), Display(Name = "Confirm password")] public string ConfirmPassword { get; set; } = ""; // Catch typing mistakes.
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page(); // Return field-specific errors.
        var user = new IdentityUser { UserName = Input.Email.Trim(), Email = Input.Email.Trim() }; // Let Identity assign the key.
        var result = await users.CreateAsync(user, Input.Password); // Store a salted password hash, never plaintext.
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError("", error.Description); // Show safe Identity validation errors.
            return Page();
        }
        await signIn.SignInAsync(user, isPersistent: false); // Issue the authenticated session cookie.
        return LocalRedirect("/profile"); // Start onboarding with the profile.
    }
}
