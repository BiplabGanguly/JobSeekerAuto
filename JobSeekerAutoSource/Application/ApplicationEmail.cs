using System.Text;
using JobSeekerAutoSource.Domain;

namespace JobSeekerAutoSource.Application;

// Keep formatting independent from SMTP and EF, so previews and delivered messages use identical wording.
public static class ApplicationEmail
{
    // Capture only values actually prepared for the provider, not the entire profile or all saved answers.
    public static string FormatInformation(PreparedApplication prepared, string resumePath)
    {
        var text = new StringBuilder(); // Build a readable plain-text snapshot.
        foreach (var (key, value) in prepared.Fields.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (prepared.DisplayAnswers?.TryGetValue(key, out var readable) == true)
                text.AppendLine($"{readable} (provider field {key}: {value})"); // Show both the candidate's answer and the actual provider value.
            else text.AppendLine($"{key.Replace('_', ' ')}: {value}"); // Include the exact submitted field values.
        }
        text.AppendLine($"Résumé: resume{Path.GetExtension(resumePath)} (application attachment prepared; not attached to this outcome notification)"); // Never attach the résumé to a notification.
        return text.ToString(); // Store the snapshot before submission for recovery.
    }

    public static (string Subject, string Body) Compose(ApplicationRecord record)
    {
        var simulated = record.Mode == SubmissionMode.Simulated; // A demo is never a genuine employer application.
        var emailJob = record.Job?.Source == EmailJobRules.Source; // Email transport acceptance is not HR acknowledgement.
        var outcome = record.Status switch // Do not claim success for skipped, failed or uncertain outcomes.
        {
            ApplicationStatus.Submitted when simulated => "SIMULATED success — no real job application was sent",
            ApplicationStatus.Submitted when emailJob => "Application email accepted by SMTP — HR receipt not confirmed",
            ApplicationStatus.Submitted => "Successfully applied — employer accepted the application",
            ApplicationStatus.NeedsAttention when emailJob => "Email delivery unconfirmed — check Sent mail before any retry",
            ApplicationStatus.NeedsAttention => "Outcome unknown — employer confirmation is required",
            ApplicationStatus.Failed when emailJob => "Application email rejected by SMTP",
            ApplicationStatus.Failed => "Not successfully applied — employer rejected the request",
            ApplicationStatus.Skipped => "Not submitted — application skipped",
            _ => "Not completed"
        };
        var body = new StringBuilder(); // Plain text avoids rendering untrusted employer HTML.
        body.AppendLine("JobSeeker Auto — application update"); // Identify the app.
        body.AppendLine($"Company: {record.EmailCompany}"); // Snapshot at the time of the attempt.
        body.AppendLine($"Role: {record.EmailRole}");
        if (!string.IsNullOrWhiteSpace(record.RecruiterEmail)) body.AppendLine($"Recruiter email: {record.RecruiterEmail}"); // Preserve the exact destination.
        if (record.SentUtc is DateTime sent) body.AppendLine($"Email accepted (UTC): {sent:yyyy-MM-dd HH:mm:ss}"); // Record SMTP acceptance, not an HR acknowledgement. // Name the posting.
        body.AppendLine($"Apply link: {(simulated && !emailJob ? "Not available — fictional demo job" : string.IsNullOrWhiteSpace(record.EmailApplyUrl) ? "Employer did not provide a public link" : record.EmailApplyUrl)}"); // Never invent a demo or employer URL.
        body.AppendLine($"Status: {outcome}"); // Explain whether the user really applied.
        body.AppendLine($"Detail: {record.Reason}"); // Include the stored safe reason.
        if (record.ConfirmationId is not null) body.AppendLine($"Confirmation: {record.ConfirmationId}"); // Include returned identifier if available.
        body.AppendLine(); // Separate the outcome and the payload.
        body.AppendLine(simulated ? "Information prepared for the simulated application (not transmitted):" : record.Status == ApplicationStatus.Submitted ? "Information provided in the application:" : "Information prepared for the attempt (delivery/acceptance not confirmed):"); // Be precise about what was actually sent.
        body.Append(record.EmailInformation); // Preserve exact prepared details, not updated profile values.
        return ($"JobSeeker Auto: {record.Status} ({record.Mode})", body.ToString()); // A fixed subject avoids header injection from provider text.
    }
}
