using System.Net; // SMTP credentials are used transiently.
using System.Net.Mail; // Built-in STARTTLS sending and MIME attachments.
using System.Net.Mime; // Attachment content type.
using JobSeekerAutoSource.Application; // Use the existing application provider contract.
using JobSeekerAutoSource.Domain; // Job and outcome states.

namespace JobSeekerAutoSource.Infrastructure;

// The SMTP helper is shared by HR applications and candidate outcome notifications.
public sealed class SmtpEmailTransport : ISmtpEmailTransport
{
    public async Task SendAsync(SenderConnection connection, string to, string subject, string body, string? resumePath, CancellationToken ct)
    {
        using var mail = new MailMessage { From = new MailAddress(EmailJobRules.SingleAddress(connection.Address)), Subject = subject, Body = body, IsBodyHtml = false }; // Plain text prevents HTML/script injection.
        mail.To.Add(new MailAddress(EmailJobRules.SingleAddress(to))); // Exactly one explicit recipient.
        if (resumePath is not null)
        {
            var ext = Path.GetExtension(resumePath); // File already validated and resolved from private storage.
            var attachment = new Attachment(resumePath, ext == ".pdf" ? MediaTypeNames.Application.Pdf : "application/vnd.openxmlformats-officedocument.wordprocessingml.document"); // Actual PDF/DOCX attachment, not a file link.
            attachment.Name = "resume" + ext; // Never reveal the generated storage filename.
            mail.Attachments.Add(attachment); // MailMessage disposes the attachment stream.
        }
        using var client = new SmtpClient(connection.Host, connection.Port) { EnableSsl = true, UseDefaultCredentials = false, Timeout = 30000 }; // Require STARTTLS with normal certificate validation.
        if (!connection.Anonymous) client.Credentials = new NetworkCredential(connection.Address, connection.Password); // Only the connected owner's credential.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); // Honor host shutdown.
        timeout.CancelAfter(TimeSpan.FromSeconds(30)); // Bound network time.
        await client.SendMailAsync(mail, timeout.Token); // Mail server acceptance is not HR acknowledgement.
    }
}

public sealed class EmailApplicationProvider(IEmailDraftPlanner planner, ISenderAccounts senders, IWorkspaceStore workspace, SmtpEmailTransport smtp) : IApplicationProvider
{
    public string AnalysisVersion => planner.Version; // Invalidate cached skips when prompt or model changes.
    public string Source => EmailJobRules.Source; // Only the new private queue is processed.
    public bool CanSubmit => true; // Per-job mode and per-user authorization are checked in preparation and claim.

    public async Task<PreparedApplication> PrepareAsync(JobPosting job, CandidateProfile profile, CancellationToken ct)
    {
        var preference = await workspace.GetPreferencesAsync(profile.UserId, ct); // Current saved constraints.
        if (preference is null || !preference.AutoApplyEnabled) return PreparedApplication.Skip("Save preferences and enable automatic sending."); // Never draft a disabled account.
        if (EmailJobRules.Reject(job, profile, preference) is string rejected) return PreparedApplication.Skip(rejected); // Owner and deterministic filters.
        var real = job.Mode == SubmissionMode.Real; // A preview can never be converted to a real application implicitly.
        SenderConnection? sender = null; // Preview needs no mailbox or credentials.
        if (real)
        {
            if (!preference.AllowRealSubmissions) return PreparedApplication.Skip("Real HR emails are not enabled in preferences."); // Explicit opt-in.
            sender = await senders.ConnectAsync(profile.UserId, ct); // Resolve the owner's account server-side.
            if (sender is null) return PreparedApplication.Skip("Connect or reconnect your sending email in Email settings."); // Missing credentials prevent external sending.
        }
        if (!planner.IsConfigured) return PreparedApplication.Skip("Configure your Gemini API key before processing."); // No external mail or fake success without the configured model.
        var match = await planner.AnalyzeAsync(job, profile, preference, ct); // First Gemini request extracts facts and matches requirements.
        if (match.SkipReason is string reason) return PreparedApplication.Skip(reason, definitive: true, metadata: match.Metadata); // Rejected jobs never make a drafting request.
        var recipientHost = new MailAddress(job.HrEmail).Host; // Test-only domains must not be contacted in real mode.
        if (real && (recipientHost.EndsWith(".test", StringComparison.OrdinalIgnoreCase) || recipientHost.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))) return PreparedApplication.Skip("Synthetic test recipient is preview-only.", definitive: true, metadata: match.Metadata); // Prevent accidental external test email.
        EmailDraft draft;
        try { draft = await planner.DraftAsync(job, profile, match, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Analysis completed even though the draft failed. Preserve the normal five-minute retry.
            return PreparedApplication.Skip("AI draft unavailable after Gemini matched this job. No email was sent.", definitive: false, metadata: match.Metadata);
        }
        var fields = new Dictionary<string, string> { ["From"] = sender?.Address ?? profile.Email, ["To"] = job.HrEmail, ["Subject"] = draft.Subject, ["Body"] = draft.Body, ["Analysis"] = draft.Analysis }; // Exact preview and delivered payload; no password.
        return new PreparedApplication(fields, SenderVersion: sender?.UpdatedUtc, Metadata: match.Metadata); // Carry only the connection version into the claim.
    }

    public async Task<SubmissionResult> SubmitAsync(JobPosting job, PreparedApplication prepared, string resumePath, string attemptKey, CancellationToken ct)
    {
        if (job.Mode == SubmissionMode.Simulated) return new(ApplicationStatus.Submitted, "Simulated email prepared; nothing was sent to HR.", "PREVIEW-" + attemptKey[..10]); // No SMTP or real-application claim in preview.
        var sender = await senders.ConnectAsync(job.OwnerId!, ct); // Re-resolve credentials immediately before network I/O.
        if (sender is null || sender.UpdatedUtc != prepared.SenderVersion || sender.Address != prepared.Fields["From"]) return new(ApplicationStatus.Skipped, "Sender connection changed before sending; no email was sent."); // Safe no-request release.
        if (!File.Exists(resumePath) || prepared.Fields["To"] != job.HrEmail) return new(ApplicationStatus.Skipped, "Résumé or recipient changed before sending; no email was sent."); // Validate exact attachment and recipient.
        try
        {
            await smtp.SendAsync(sender, job.HrEmail, prepared.Fields["Subject"], prepared.Fields["Body"], resumePath, ct); // Send only from saved account to explicit contact.
            return new(ApplicationStatus.Submitted, "Email accepted by the SMTP server; HR receipt or acknowledgement is not confirmed."); // No fabricated confirmation ID.
        }
        catch (SmtpFailedRecipientException) { return new(ApplicationStatus.Failed, "SMTP server rejected the recruitment recipient; no automatic resend."); } // Known recipient rejection.
        catch (Exception) { return new(ApplicationStatus.NeedsAttention, "Email delivery could not be confirmed; check Sent mail and HR before retrying."); } // Ambiguous outcomes never blindly retry.
    }
}
