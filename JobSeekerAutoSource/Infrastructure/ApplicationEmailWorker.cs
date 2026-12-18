using System.Net;
using System.Net.Mail;
using JobSeekerAutoSource.Application;
using JobSeekerAutoSource.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobSeekerAutoSource.Infrastructure;

// SMTP is explicitly configured by the local operator; preview mode never contacts a mail service.
public sealed class ApplicationMailOptions
{
    public string Mode { get; set; } = "Preview"; // Preview or Smtp.
    public string Host { get; set; } = ""; // SMTP server hostname.
    public int Port { get; set; } = 587; // Explicit TLS upgrade (STARTTLS).
    public string SenderAddress { get; set; } = ""; // Authorized From address.
    public string Username { get; set; } = ""; // Set via user secrets or environment variables.
    public string Password { get; set; } = ""; // Use a mail app password or authorized relay credential, never commit it.
}

// The delivery worker is independent of the job worker and never retries a job application.
public sealed class ApplicationEmailWorker(IDbContextFactory<JobDbContext> factory, ApplicationMailOptions options, ISenderAccounts senders, SmtpEmailTransport smtp, ILogger<ApplicationEmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3)); // Dispatch mail promptly without delaying job searches.
        var recovered = false; // Recover orphaned sends once after host startup.
        do
        {
            try
            {
                if (!recovered)
                {
                    await using var db = await factory.CreateDbContextAsync(stoppingToken); // Fresh context for startup recovery.
                    await db.Applications.Where(a => a.EmailStatus == ApplicationEmailStatus.Sending).ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.EmailStatus, ApplicationEmailStatus.NeedsAttention)
                        .SetProperty(a => a.EmailDeliveryNote, "Mail delivery was interrupted; check the recipient inbox before resending."), stoppingToken); // Never blindly resend an ambiguous email.
                    recovered = true; // Normal dispatch can begin.
                }
                await DispatchAsync(stoppingToken); // Process queued application outcomes.
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; } // Normal shutdown.
            catch (Exception ex) { logger.LogWarning("Email cycle failed ({ErrorType}); will check queue again", ex.GetType().Name); } // Never log message contents or addresses.
        }
        while (await timer.WaitForNextTickAsync(stoppingToken)); // Continue even if no browser is open.
    }

    private async Task DispatchAsync(CancellationToken ct)
    {
        await using var read = await factory.CreateDbContextAsync(ct); // Read only pending IDs, not all private messages.
        var ids = await read.Applications.Where(a => a.EmailStatus == ApplicationEmailStatus.Pending).OrderBy(a => a.Id).Select(a => a.Id).Take(20).ToListAsync(ct); // Limit each dispatch batch.
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested(); // Respect host shutdown.
            await using var db = await factory.CreateDbContextAsync(ct); // Use a fresh context per message.
            var claimed = await db.Applications.Where(a => a.Id == id && a.EmailStatus == ApplicationEmailStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.EmailStatus, ApplicationEmailStatus.Sending), ct); // Atomically claim the queued email.
            if (claimed != 1) continue; // It was already handled.
            var record = await db.Applications.Include(a => a.Job).SingleAsync(a => a.Id == id, ct); // Load the immutable attempt snapshot.
            try
            {
                if (record.Job.Source == EmailJobRules.Source && record.Mode == SubmissionMode.Real)
                {
                    var connection = await senders.ConnectAsync(record.UserId, ct); // Use the exact sender account for its own outcome notification.
                    if (connection is null || connection.Address != record.EmailRecipient || connection.UpdatedUtc != record.SenderVersion)
                    {
                        record.EmailStatus = ApplicationEmailStatus.Failed; // The original sender was disconnected or changed.
                        record.EmailDeliveryNote = "Original sender connection changed; review the saved outcome in history."; // Never expose the outcome to a new mailbox.
                    }
                    else
                    {
                        var notification = ApplicationEmail.Compose(record); // Same snapshot as the owner-only preview.
                        await smtp.SendAsync(connection, record.EmailRecipient, notification.Subject, notification.Body, null, ct); // No résumé attachment in the candidate notification.
                        record.EmailStatus = ApplicationEmailStatus.Sent; // SMTP acceptance, not guaranteed inbox delivery.
                        record.EmailDeliveryNote = "Outcome email accepted by your configured SMTP server."; // Distinct from job delivery status.
                    }
                }
                else if (record.Job.Source == EmailJobRules.Source || options.Mode.Equals("Preview", StringComparison.OrdinalIgnoreCase))
                {
                    record.EmailStatus = ApplicationEmailStatus.Previewed; // Keep the complete email available in owner-only history.
                    record.EmailDeliveryNote = "Local preview only; no email sent externally."; // Make preview unmistakable.
                }
                else if (!options.Mode.Equals("Smtp", StringComparison.OrdinalIgnoreCase) || !IsConfigured(options) || !MailAddress.TryCreate(record.EmailRecipient, out _))
                {
                    record.EmailStatus = ApplicationEmailStatus.Failed; // Known configuration failure; no network request.
                    record.EmailDeliveryNote = "Mail settings or recipient are invalid. Review SMTP configuration."; // No secret details.
                }
                else
                {
                    var message = ApplicationEmail.Compose(record); // Reuse the identical owner-visible notification.
                    using var mail = new MailMessage { From = new MailAddress(options.SenderAddress), Subject = message.Subject, Body = message.Body }; // Build a plain-text notification.
                    mail.To.Add(new MailAddress(record.EmailRecipient)); // Exactly one registered recipient; never parse a recipient list.
                    mail.IsBodyHtml = false; // Treat external field values as plain text.
                    using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = true, Timeout = 30000, UseDefaultCredentials = false }; // Require STARTTLS; never send unencrypted credentials.
                    if (!string.IsNullOrWhiteSpace(options.Username)) client.Credentials = new NetworkCredential(options.Username, options.Password); // Optional authorized SMTP authentication.
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); // Bound the request and respect shutdown.
                    timeout.CancelAfter(TimeSpan.FromSeconds(30)); // Do not let a dead mail server block the worker.
                    await client.SendMailAsync(mail, timeout.Token); // Real email only when SMTP is deliberately configured.
                    record.EmailStatus = ApplicationEmailStatus.Sent; // Mail server accepted the message; inbox delivery is not guaranteed.
                    record.EmailDeliveryNote = "Accepted by the configured SMTP server."; // Distinguish acceptance from final delivery.
                }
            }
            catch (Exception ex)
            {
                record.EmailStatus = ApplicationEmailStatus.NeedsAttention; // A timeout/error may happen after SMTP acceptance.
                record.EmailDeliveryNote = "Mail delivery could not be confirmed. Check SMTP settings and inbox."; // Never retry the application or send a duplicate automatically.
                logger.LogWarning("Email for application {ApplicationId} failed ({ErrorType})", id, ex.GetType().Name); // Safe technical diagnostics only.
            }
            record.EmailProcessedUtc = DateTime.UtcNow; // Record when the notification was resolved.
            await db.SaveChangesAsync(CancellationToken.None); // Persist even during graceful shutdown.
            logger.LogInformation("Application {ApplicationId} email state {EmailStatus}", id, record.EmailStatus); // Do not log PII.
        }
    }

    private static bool IsConfigured(ApplicationMailOptions settings) => !string.IsNullOrWhiteSpace(settings.Host) &&
        settings.Port is > 0 and <= 65535 && MailAddress.TryCreate(settings.SenderAddress, out _) &&
        (string.IsNullOrWhiteSpace(settings.Username) == string.IsNullOrWhiteSpace(settings.Password)); // Require valid sender and paired credentials.
}
