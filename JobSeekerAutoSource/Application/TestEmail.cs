using System.ComponentModel.DataAnnotations; // Validate the manually entered test recipient.
using System.Globalization; // Format saved years of experience consistently.
using System.Net.Mail; // Distinguish SMTP recipient rejection from uncertain delivery.
using JobSeekerAutoSource.Domain; // Read the candidate's approved personal data.

namespace JobSeekerAutoSource.Application;

// A test sends one actual email through the candidate's saved SMTP account, not the job worker.
public interface ISmtpEmailTransport
{
    Task SendAsync(SenderConnection connection, string to, string subject, string body, string? resumePath, CancellationToken ct); // Shared SMTP contract for manual tests.
}

public sealed class TestEmailInput
{
    [Required, EmailAddress, StringLength(255)] public string Recipient { get; set; } = ""; // Exactly one user-chosen test destination.
}

public record TestEmailResult(bool Accepted, string Message); // Show a safe result without returning passwords or SMTP diagnostics.

// Separate, process-local safety limit; the automatic application limit remains untouched.
public sealed class TestEmailThrottle
{
    private readonly object gate = new(); // Synchronize test attempts across browser tabs.
    private readonly Dictionary<string, List<DateTime>> attempts = new(); // Track recent test attempts by authenticated owner.

    public bool TryReserve(string owner, DateTime now)
    {
        lock (gate) // Check and reserve atomically before SMTP is called.
        {
            foreach (var stale in attempts.Keys.ToArray()) // Remove expired entries so memory is bounded by recent use.
            {
                attempts[stale].RemoveAll(time => time <= now.AddHours(-1)); // Keep only attempts from the last hour.
                if (attempts[stale].Count == 0) attempts.Remove(stale); // Release inactive owners.
            }
            if (!attempts.TryGetValue(owner, out var recent)) attempts[owner] = recent = new(); // Create an owner-specific bucket.
            if (recent.Count >= 5 || (recent.Count > 0 && recent[^1] > now.AddSeconds(-30))) return false; // One attempt per 30 seconds, at most five hourly.
            recent.Add(now); // Failed or ambiguous network attempts also count toward the test limit.
            return true; // Only this call may continue.
        }
    }
}

public sealed class TestEmailService(IWorkspaceStore workspace, IResumeStorage resumes, ISenderAccounts senders, ISmtpEmailTransport smtp, TestEmailThrottle throttle)
{
    public static (string Subject, string Body) Compose(CandidateProfile profile, JobPreference? preferences)
    {
        var role = Rules.List(preferences?.Titles ?? "").FirstOrDefault(); // Use the first saved target title when available.
        var roleText = !string.IsNullOrWhiteSpace(role) && role.Length <= 150 && EmailJobRules.SafeHeader(role) ? role : "a suitable position"; // A fixed fallback avoids invented vacancy details and unsafe headers.
        var subject = $"[TEST] Application for {roleText}"; // Mark the email clearly as a non-application.
        var skills = string.Join(", ", Rules.List(profile.Skills)); // Display only declared skills.
        var experience = ApplicationLetter.Experience(profile.YearsExperience);
        var qualifications = profile.YearsExperience == 0
            ? $"{experience}, I would welcome the opportunity to apply my skills in {skills}."
            : $"I have {experience} of professional experience. My skills include {skills}.";
        var letter = ApplicationLetter.Format(profile, subject, $"I am writing to apply for {roleText}.\n\n{qualifications}");
        return (letter.Subject, letter.Body + "\n\n---\nThis is a JobSeeker Auto SMTP test email, not an actual job application.");
    }
    public async Task<TestEmailResult> SendAsync(string owner, TestEmailInput input, CancellationToken ct = default)
    {
        Validator.ValidateObject(input, new ValidationContext(input), true); // Enforce form validation on the server too.
        var recipient = EmailJobRules.SingleAddress(input.Recipient); // Reject address lists and header injection.
        var profile = await workspace.GetProfileAsync(owner, ct); // Load only the authenticated candidate's saved profile.
        if (profile is null || profile.UserId != owner || string.IsNullOrWhiteSpace(profile.FirstName) || string.IsNullOrWhiteSpace(profile.LastName) || string.IsNullOrWhiteSpace(profile.Email) || string.IsNullOrWhiteSpace(profile.Phone) || Rules.List(profile.Skills).Length == 0)
            return new(false, "Save your complete Profile before sending a test email."); // Do not invent missing candidate details.
        var resume = resumes.Resolve(profile.ResumeFile); // Resolve only this owner's generated private résumé filename.
        if (resume is null) return new(false, "Upload and save a PDF or DOCX resume in Profile first."); // Always include an actual résumé.
        var sender = await senders.ConnectAsync(owner, ct); // Resolve the currently saved SMTP credentials on the server.
        if (sender is null) return new(false, "Save or reconnect your sending account first."); // No test without a valid saved connection.
        var preferences = await workspace.GetPreferencesAsync(owner, ct); // Optional role title; automation consent is not required.
        var (subject, body) = Compose(profile, preferences); // Build a fixed, readable message locally.
        if (!throttle.TryReserve(owner, DateTime.UtcNow)) return new(false, "Please wait at least 30 seconds between tests. You can try up to 5 tests per hour."); // Avoid rapid manual sending.
        try
        {
            await smtp.SendAsync(sender, recipient, subject, body, resume, ct); // Use the same protected SMTP transport and attachment as a real job email.
            return new(true, "Test email accepted by the SMTP server. Check the recipient inbox or spam folder for the message and resume attachment."); // SMTP acceptance does not guarantee inbox delivery.
        }
        catch (SmtpFailedRecipientException) { return new(false, "The SMTP server rejected the test recipient. Check the email address."); } // Known rejection.
        catch (Exception) { return new(false, "Test email delivery could not be confirmed. Check your saved email, app password and SMTP setup, then check Sent mail before retrying."); } // Do not expose secrets or automatically retry uncertain sends.
    }
}
